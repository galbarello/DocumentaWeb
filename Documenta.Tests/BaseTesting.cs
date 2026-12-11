using System.Text;
using Documenta.Infrastructure;
using Documenta.Infrastructure.Domain;
using NUnit.Framework;

namespace Documenta.Tests;

/// <summary>
/// Base class for testing application services that host event-sourced aggregates.
/// </summary>
public abstract class ApplicationServiceSpec : IListSpecifications
{
    private readonly List<Event> _given = [];
    private readonly List<Event> _then = [];
    private readonly List<Event> _givenEvents = [];
    private Command? _when;
    private bool _thenWasCalled;
    private bool _dontExecuteOnExpect;

    public Func<string> GetSpecificationName { get; set; } = () => TestContext.CurrentContext.Test.Name;

    protected static DateTime Date(int year, int month = 1, int day = 1, int hour = 0) =>
        new(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);

    protected static DateTime Time(int hour, int minute = 0, int second = 0) =>
        new(2011, 1, 1, hour, minute, second, DateTimeKind.Unspecified);

    protected abstract void SetupServices();

    protected abstract Task<Event[]> ExecuteCommandAsync(Event[] store, Command command);

    protected sealed class ExceptionThrown(string? name) : Event, IAmFakeEventForTesting
    {
        public string? Name { get; } = name;
        public string? FakeType => Name;

        public override string ToString() => $"Domain error '{Name}'";
    }

    protected void GivenMessages(params Event[] events)
    {
        _given.AddRange(events);
        foreach (var @event in events)
        {
            if (@event is SpecSetupEvent setup)
            {
                setup.Apply();
            }
            else
            {
                _givenEvents.Add(@event);
            }
        }
    }

    protected void WhenMessage(Command command)
    {
        _when = command;
    }

    [SetUp]
    public void SetUpSpecification()
    {
        _when = null;
        _given.Clear();
        _then.Clear();
        _thenWasCalled = false;
        _givenEvents.Clear();
        SetupServices();
    }

    [TearDown]
    public void TeardownSpecification()
    {
        if (!_thenWasCalled)
        {
            Assert.Fail("THEN was not called from the unit test.");
        }
    }

    public Task ExpectErrorAsync(string error) => ExpectMessagesAsync(new ExceptionThrown(error));

    public async Task ExpectMessagesAsync(params Event[] expected)
    {
        _thenWasCalled = true;
        _then.AddRange(expected);

        if (_dontExecuteOnExpect)
        {
            return;
        }

        if (_when is null)
        {
            Assert.Fail("WHEN command was not set before calling ExpectMessagesAsync.");
            return;
        }

        Event[] actual;
        var givenEvents = _givenEvents.ToArray();

        try
        {
            actual = await ExecuteCommandAsync(givenEvents, _when).ConfigureAwait(false);
        }
        catch (DomainError ex)
        {
            actual = [new ExceptionThrown(ex.Name)];
        }

        var results = CompareAssert([.. _then], actual).ToArray();

        PrintSpecification();
        PrintResults(results);

        if (results.Any(r => r.Failure is not null))
        {
            Assert.Fail("Specification failed.");
        }
    }

    protected void PrintSpecification()
    {
        TestContext.Out.WriteLine($"Fixture:       {GetType().Name.Replace("_", " ")}");
        TestContext.Out.WriteLine($"Specification: {GetSpecificationName().Replace("_", " ")}");
        TestContext.Out.WriteLine();

        if (_given.Count > 0)
        {
            TestContext.Out.WriteLine("GIVEN:");
            for (var i = 0; i < _given.Count; i++)
            {
                PrintAdjusted($"  {i + 1}. ", (_given[i].ToString() ?? string.Empty).Trim());
            }
        }
        else
        {
            TestContext.Out.WriteLine("GIVEN no events");
        }

        if (_when is not null)
        {
            TestContext.Out.WriteLine();
            TestContext.Out.WriteLine("WHEN:");
            PrintAdjusted("  ", (_when.ToString() ?? string.Empty).Trim());
        }

        TestContext.Out.WriteLine();

        if (_then.Count > 0)
        {
            TestContext.Out.WriteLine("THEN:");
            for (var i = 0; i < _then.Count; i++)
            {
                PrintAdjusted($"  {i + 1}. ", (_then[i].ToString() ?? string.Empty).Trim());
            }
        }
        else
        {
            TestContext.Out.WriteLine("THEN nothing.");
        }
    }

    protected void PrintResults(ICollection<ExpectResult> expectations)
    {
        var results = expectations.ToArray();
        var failures = results.Where(f => f.Failure is not null).ToArray();
        if (failures.Length == 0)
        {
            TestContext.Out.WriteLine();
            TestContext.Out.WriteLine("Results: [Passed]");
            return;
        }

        TestContext.Out.WriteLine();
        TestContext.Out.WriteLine("Results: [Failed]");

        for (var i = 0; i < results.Length; i++)
        {
            PrintAdjusted($"  {i + 1}. ", results[i].Expectation);
            PrintAdjusted("     ", results[i].Failure ?? "PASS");
        }
    }

    public static string GetAdjusted(string prefix, string text)
    {
        var first = true;
        var builder = new StringBuilder();
        foreach (var line in text.Split([Environment.NewLine], StringSplitOptions.None))
        {
            builder.Append(first ? prefix : new string(' ', prefix.Length));
            builder.AppendLine(line);
            first = false;
        }

        return builder.ToString();
    }

    private static void PrintAdjusted(string prefix, string text) =>
        TestContext.Out.Write(GetAdjusted(prefix, text));

    protected static IEnumerable<ExpectResult> CompareAssert(Event[] expected, Event[] actual)
    {
        var max = Math.Max(expected.Length, actual.Length);

        for (var i = 0; i < max; i++)
        {
            var ex = i < expected.Length ? expected[i] : null;
            var ac = i < actual.Length ? actual[i] : null;

            var expectedString = ex?.ToString() ?? "No event expected";
            var actualString = ac?.ToString() ?? "No event actually";

            var result = new ExpectResult { Expectation = expectedString };

            var realDiff = CompareObjects.FindDifferences(ex, ac);
            if (!string.IsNullOrEmpty(realDiff))
            {
                var stringRepresentationsDiffer = expectedString != actualString;
                result.Failure = stringRepresentationsDiffer
                    ? GetAdjusted("Was:  ", actualString)
                    : GetAdjusted("Diff: ", realDiff);
            }

            yield return result;
        }
    }

    public sealed class ExpectResult
    {
        public string? Failure { get; set; }
        public string Expectation { get; init; } = string.Empty;
    }

    public IEnumerable<SpecificationInfo> ListSpecifications()
    {
        var type = GetType();
        if (type.IsAbstract)
        {
            yield break;
        }

        _dontExecuteOnExpect = true;
        try
        {
            var methods = type.GetMethods().Where(m => m.IsDefined(typeof(TestAttribute), true)).ToArray();
            foreach (var method in methods)
            {
                SetUpSpecification();
                var invocation = method.Invoke(this, null);
                if (invocation is Task task)
                {
                    task.GetAwaiter().GetResult();
                }

                yield return new SpecificationInfo
                {
                    CaseName = method.Name.Replace("_", " "),
                    GroupName = type.Name.Replace("_", " "),
                    Given = [.. _givenEvents],
                    When = _when,
                    Then = [.. _then]
                };
            }
        }
        finally
        {
            _dontExecuteOnExpect = false;
        }
    }
}
