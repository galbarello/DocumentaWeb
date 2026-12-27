using CsCheck;
using Documenta.Domain.GatePass;
using NUnit.Framework;

namespace Documenta.Tests.PropertyBased;

[TestFixture]
public class ContractorAnalyticsPropertyTests
{
    [Test]
    public void CompositeRiskScore_IsBoundedAndMonotonicWithGrades()
    {
        Gen.Select(
                Gen.Double[0, 100],
                Gen.Double[0, 100],
                Gen.Double[0, 100],
                Gen.Double[0, 100],
                Gen.Double[0, 100])
            .Sample(t =>
            {
                var (readiness, firstPass, denial, waiver, preUse) = t;
                var score = ContractorAnalyticsService.ComputeCompositeRiskScore(
                    readiness, firstPass, denial, waiver, preUse);
                var grade = ContractorAnalyticsService.GradeFromScore(score);

                Assert.That(score, Is.InRange(0.0, 100.0));
                Assert.That(grade, Is.AnyOf("A", "B", "C", "D"));

                var higherReadiness = ContractorAnalyticsService.ComputeCompositeRiskScore(
                    Math.Min(100.0, readiness + 10.0), firstPass, denial, waiver, preUse);
                Assert.That(higherReadiness, Is.GreaterThanOrEqualTo(score));

                var higherDenial = ContractorAnalyticsService.ComputeCompositeRiskScore(
                    readiness, firstPass, Math.Min(100.0, denial + 10.0), waiver, preUse);
                Assert.That(higherDenial, Is.LessThanOrEqualTo(score));
            }, iter: 200);
    }

    [Test]
    public void EscapeCsv_AlwaysNeutralizesFormulaPrefixes()
    {
        Gen.Select(Gen.OneOf(Gen.Const('='), Gen.Const('+'), Gen.Const('-'), Gen.Const('@')), Gen.String.AlphaNumeric)
            .Sample(t =>
            {
                var raw = t.Item1 + t.Item2;
                var escaped = ContractorAnalyticsService.EscapeCsv(raw);
                Assert.That(escaped, Does.StartWith("'"));
            }, iter: 100);
    }
}
