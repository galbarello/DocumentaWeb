using Documenta.Domain.GatePass;
using Documenta.Infrastructure.Bus;
using Documenta.Infrastructure.Observability;
using Documenta.Infrastructure.Storage.Blobs;
using Documenta.Web.Ai;

namespace Documenta.Web;

/// <summary>
/// Zero-token deterministic state machine that turns an inbound WhatsApp document/photo
/// into a <see cref="SubmitCredentialCommand"/> and replies with the pre-verification summary.
/// </summary>
public sealed class WhatsAppConversationEngine(
    IWhatsAppSessionStore sessionStore,
    IGatePassReadStore readStore,
    IBlobStorage blobStorage,
    PaymentClearanceEvaluator paymentEvaluator,
    ISender commandBus,
    CredentialPreVerificationCoordinator preVerifier,
    EmergencyWaiverEscalationService? waiverEscalation = null,
    ITenantPrivacyPolicyStore? privacyPolicies = null,
    IConfiguration? configuration = null)
{
    public static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(30);
    public const double BorderlineConfidenceThreshold = 0.25;

    public Task<WhatsAppIngestSession?> GetSessionAsync(string normalizedPhone, CancellationToken ct = default) =>
        sessionStore.GetAsync(normalizedPhone, ct);

    public async Task<string> StartFromMediaAsync(
        WhatsAppContactLink link,
        InboundWhatsAppMessage msg,
        MediaFetchResult media,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var rules = await LoadCandidateRulesAsync(link, now, ct).ConfigureAwait(false);
        if (rules.Count == 0)
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.NoRulesText(link.Locale);
        }

        var safeName = string.IsNullOrWhiteSpace(msg.FileName)
            ? $"whatsapp-{msg.MessageId}{MediaSniffer.Extension(media.ContentType)}"
            : msg.FileName;
        await using var stream = new MemoryStream(media.Bytes, writable: false);
        var stored = await blobStorage.PutEvidenceAsync(link.TenantId, stream, safeName, media.ContentType, ct).ConfigureAwait(false);

        var hint = WhatsAppPrompts.InspectDocument(media.Bytes, media.ContentType, rules);
        var session = new WhatsAppIngestSession(
            Phone: link.Phone,
            TenantId: link.TenantId,
            ContractorOrgId: link.ContractorOrgId,
            Locale: link.Locale,
            Step: WhatsAppSessionStep.AwaitingRule,
            StorageKey: stored.StorageKey,
            Sha256Hex: stored.Sha256Hex,
            FileName: stored.FileName,
            ContentType: stored.ContentType,
            RuleOptions: rules,
            SelectedRule: null,
            SubjectOptions: [],
            SelectedSubjectId: null,
            SelectedSubjectLabel: null,
            DetectedPolicyNumber: hint.PolicyNumber,
            DetectedExpiryUtc: hint.ExpiresAtUtc,
            DetectedPeriod: hint.BillingPeriod,
            InvalidAttempts: 0,
            ExpiresAtUtc: now.Add(SessionTtl));

        if (hint.MatchedRule is not null && rules.Count > 1)
        {
            var hinted = session with { Step = WhatsAppSessionStep.AwaitingHintConfirm, SelectedRule = hint.MatchedRule };
            await sessionStore.SaveAsync(hinted, ct).ConfigureAwait(false);
            return WhatsAppPrompts.HintConfirmPrompt(link.Locale, hint.MatchedRule, hint.BillingPeriod);
        }

        var pendingCount = rules.Count(r => r.IsPending);
        if (rules.Count == 1 || pendingCount == 1)
        {
            var auto = rules.Count == 1 ? rules[0] : rules.First(r => r.IsPending);
            var confirmHintPeriod = hint.MatchedRule?.RuleCode == auto.RuleCode;
            return await AdvanceAfterRuleSelectedAsync(
                link, session with { SelectedRule = auto }, now, confirmHintPeriod, ct).ConfigureAwait(false);
        }

        await sessionStore.SaveAsync(session, ct).ConfigureAwait(false);
        return WhatsAppPrompts.RuleMenuPrompt(link.Locale, rules);
    }

    public async Task<string> ContinueFromTextAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        string? text,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (now >= session.ExpiresAtUtc)
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.ExpiredSessionText(link.Locale);
        }

        if (WhatsAppPrompts.IsCancel(text))
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.CancelledText(link.Locale);
        }

        return session.Step switch
        {
            WhatsAppSessionStep.AwaitingHintConfirm => await HandleHintConfirmAsync(link, session, text, now, ct).ConfigureAwait(false),
            WhatsAppSessionStep.AwaitingRule => await HandleRuleChoiceAsync(link, session, text, now, ct).ConfigureAwait(false),
            WhatsAppSessionStep.AwaitingSubject => await HandleSubjectChoiceAsync(link, session, text, now, ct).ConfigureAwait(false),
            WhatsAppSessionStep.AwaitingDates => await HandleDatesInputAsync(link, session, text, now, ct).ConfigureAwait(false),
            WhatsAppSessionStep.AwaitingWaiverEscalation => await HandleWaiverEscalationAsync(link, session, text, now, ct).ConfigureAwait(false),
            _ => WhatsAppPrompts.CancelledText(link.Locale)
        };
    }

    private async Task<string> HandleHintConfirmAsync(
        WhatsAppContactLink link, WhatsAppIngestSession session, string? text, DateTimeOffset now, CancellationToken ct)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed == "1" && session.SelectedRule is not null)
        {
            return await AdvanceAfterRuleSelectedAsync(link, session, now, confirmPeriodFromHint: true, ct).ConfigureAwait(false);
        }

        if (trimmed == "2")
        {
            var next = session with { Step = WhatsAppSessionStep.AwaitingRule, SelectedRule = null, InvalidAttempts = 0 };
            await sessionStore.SaveAsync(next, ct).ConfigureAwait(false);
            return WhatsAppPrompts.RuleMenuPrompt(link.Locale, session.RuleOptions);
        }

        return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
    }

    private async Task<string> HandleRuleChoiceAsync(
        WhatsAppContactLink link, WhatsAppIngestSession session, string? text, DateTimeOffset now, CancellationToken ct)
    {
        if (WhatsAppPrompts.TryParseChoice(text, session.RuleOptions.Count, out var idx))
        {
            return await AdvanceAfterRuleSelectedAsync(
                link, session with { SelectedRule = session.RuleOptions[idx] }, now, confirmPeriodFromHint: false, ct).ConfigureAwait(false);
        }

        return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
    }

    private async Task<string> HandleSubjectChoiceAsync(
        WhatsAppContactLink link, WhatsAppIngestSession session, string? text, DateTimeOffset now, CancellationToken ct)
    {
        var chosen = MatchSubject(text, session.SubjectOptions);
        if (chosen is not null)
        {
            var next = session with { SelectedSubjectId = chosen.SubjectId, SelectedSubjectLabel = chosen.Label };
            return await AdvanceAfterSubjectSelectedAsync(link, next, now, confirmPeriodFromHint: false, ct).ConfigureAwait(false);
        }

        return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
    }

    private async Task<string> HandleDatesInputAsync(
        WhatsAppContactLink link, WhatsAppIngestSession session, string? text, DateTimeOffset now, CancellationToken ct)
    {
        var rule = session.SelectedRule!;
        var trimmed = (text ?? string.Empty).Trim();
        if (rule.Periodicity == RulePeriodicity.MonthlyRolling)
        {
            if (trimmed == "1")
            {
                return await SubmitAsync(link, session, DefaultPeriod(session, now), null, now, ct).ConfigureAwait(false);
            }

            if (WhatsAppPrompts.TryParseBillingPeriod(trimmed, out var period))
            {
                return await SubmitAsync(link, session, period, null, now, ct).ConfigureAwait(false);
            }

            return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
        }

        if (trimmed == "1" && session.DetectedExpiryUtc is not null && session.DetectedExpiryUtc.Value > now)
        {
            return await SubmitAsync(link, session, null, session.DetectedExpiryUtc, now, ct).ConfigureAwait(false);
        }

        if (WhatsAppPrompts.TryParseDateToken(trimmed, out var expiry) && expiry > now)
        {
            return await SubmitAsync(link, session, null, expiry, now, ct).ConfigureAwait(false);
        }

        return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
    }

    private async Task<string> AdvanceAfterRuleSelectedAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        DateTimeOffset now,
        bool confirmPeriodFromHint,
        CancellationToken ct)
    {
        var rule = session.SelectedRule!;
        if (privacyPolicies is not null)
        {
            var policy = await privacyPolicies.GetOrDefaultAsync(link.TenantId, ct).ConfigureAwait(false);
            if (policy.WhatsAppLinkOnlyForSensitivePii
                && (policy.MatchesSensitivePii(rule.RuleCode) || policy.MatchesSensitivePii(rule.DisplayName)))
            {
                await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
                DocumentaTelemetry.WhatsAppMedia.Add(1, new KeyValuePair<string, object?>("outcome", "rejected-pii-link-only"));
                var portal = configuration?["WhatsApp:PortalUrl"] ?? "https://app.documenta.example/contractor";
                return WhatsAppPrompts.SensitivePiiLinkOnlyText(link.Locale, portal);
            }
        }

        if (rule.AppliesTo == RuleSubjectScope.ContractorOrg)
        {
            var orgSession = session with
            {
                SelectedSubjectId = link.ContractorOrgId,
                SelectedSubjectLabel = link.ContractorOrgId,
                InvalidAttempts = 0
            };
            return await AdvanceAfterSubjectSelectedAsync(link, orgSession, now, confirmPeriodFromHint, ct).ConfigureAwait(false);
        }

        if (rule.AppliesTo == RuleSubjectScope.Worker && !string.IsNullOrWhiteSpace(link.WorkerId))
        {
            var workers = await readStore.GetWorkersAsync(link.TenantId, link.ContractorOrgId, ct).ConfigureAwait(false);
            var matched = workers.FirstOrDefault(w =>
                string.Equals(w.Id.ToString(), link.WorkerId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(w.DocumentNumber, link.WorkerId, StringComparison.OrdinalIgnoreCase));
            var workerSubjectId = matched?.Id.ToString() ?? link.WorkerId!;
            var workerSession = session with
            {
                SelectedSubjectId = workerSubjectId,
                SelectedSubjectLabel = matched?.FullName ?? workerSubjectId,
                InvalidAttempts = 0
            };
            return await AdvanceAfterSubjectSelectedAsync(link, workerSession, now, confirmPeriodFromHint, ct).ConfigureAwait(false);
        }

        var subjects = await LoadSubjectsAsync(link, rule.AppliesTo, ct).ConfigureAwait(false);
        if (subjects.Count == 0)
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.NoSubjectsText(link.Locale, rule.AppliesTo);
        }

        var askSubject = session with
        {
            Step = WhatsAppSessionStep.AwaitingSubject,
            SubjectOptions = subjects,
            InvalidAttempts = 0
        };
        await sessionStore.SaveAsync(askSubject, ct).ConfigureAwait(false);
        return WhatsAppPrompts.SubjectMenuPrompt(link.Locale, rule.AppliesTo, subjects);
    }

    private async Task<string> AdvanceAfterSubjectSelectedAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        DateTimeOffset now,
        bool confirmPeriodFromHint,
        CancellationToken ct)
    {
        var rule = session.SelectedRule!;
        if (rule.Periodicity == RulePeriodicity.MonthlyRolling)
        {
            if (confirmPeriodFromHint && !string.IsNullOrWhiteSpace(session.DetectedPeriod))
            {
                return await SubmitAsync(link, session, session.DetectedPeriod, null, now, ct).ConfigureAwait(false);
            }

            var askPeriod = session with { Step = WhatsAppSessionStep.AwaitingDates, InvalidAttempts = 0 };
            await sessionStore.SaveAsync(askPeriod, ct).ConfigureAwait(false);
            return WhatsAppPrompts.DatesPrompt(link.Locale, rule, DefaultPeriod(session, now), null);
        }

        if (rule.RequiresExpiryDate)
        {
            var askExpiry = session with { Step = WhatsAppSessionStep.AwaitingDates, InvalidAttempts = 0 };
            await sessionStore.SaveAsync(askExpiry, ct).ConfigureAwait(false);
            return WhatsAppPrompts.DatesPrompt(link.Locale, rule, string.Empty, session.DetectedExpiryUtc);
        }

        return await SubmitAsync(link, session, null, session.DetectedExpiryUtc, now, ct).ConfigureAwait(false);
    }

    private async Task<string> SubmitAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        string? billingPeriod,
        DateTimeOffset? expiresAtUtc,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
        var rule = session.SelectedRule!;
        var actor = WhatsAppActorFactory.CreateActor(link);
        var credentialId = Guid.NewGuid();

        await commandBus.SendAsync(new SubmitCredentialCommand(
            credentialId: credentialId,
            tenantId: link.TenantId,
            contractorOrgId: link.ContractorOrgId,
            subjectScope: rule.AppliesTo,
            subjectId: session.SelectedSubjectId!,
            ruleCode: rule.RuleCode,
            storageKey: session.StorageKey,
            sha256Hex: session.Sha256Hex,
            fileName: session.FileName,
            contentType: session.ContentType,
            policyNumber: session.DetectedPolicyNumber,
            issuedAtUtc: now,
            expiresAtUtc: expiresAtUtc,
            actor: actor,
            billingPeriod: billingPeriod), ct).ConfigureAwait(false);

        var precheck = await preVerifier.PreVerifyCredentialAsync(link.TenantId, credentialId, ct).ConfigureAwait(false);
        DocumentaTelemetry.WhatsAppMedia.Add(1, new KeyValuePair<string, object?>("outcome", "submitted"));

        if (waiverEscalation is not null && NeedsWaiverEscalation(precheck))
        {
            var mismatches = BuildEscalationMismatches(precheck);
            var escalationSession = session with
            {
                Step = WhatsAppSessionStep.AwaitingWaiverEscalation,
                SubmittedCredentialId = credentialId,
                PreCheckMismatches = mismatches,
                InvalidAttempts = 0,
                ExpiresAtUtc = now.Add(SessionTtl)
            };
            await sessionStore.SaveAsync(escalationSession, ct).ConfigureAwait(false);
            return WhatsAppPrompts.WaiverEscalationOfferText(link.Locale, rule, billingPeriod, expiresAtUtc, precheck);
        }

        return WhatsAppPrompts.SubmittedSummaryText(link.Locale, rule, billingPeriod, expiresAtUtc, precheck);
    }

    private async Task<string> HandleWaiverEscalationAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        string? text,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (WhatsAppPrompts.IsWaiverEscalationConfirm(text)
            && waiverEscalation is not null
            && session.SelectedRule is not null
            && session.SubmittedCredentialId is { } credentialId)
        {
            var actor = WhatsAppActorFactory.CreateActor(link);
            var rule = session.SelectedRule;
            var req = await waiverEscalation.RequestAsync(
                tenantId: link.TenantId,
                contractorOrgId: link.ContractorOrgId,
                credentialId: credentialId,
                subjectScope: rule.AppliesTo,
                subjectId: session.SelectedSubjectId ?? link.ContractorOrgId,
                subjectLabel: session.SelectedSubjectLabel ?? session.SelectedSubjectId ?? link.ContractorOrgId,
                ruleCode: rule.RuleCode,
                ruleDisplayName: rule.DisplayName,
                preCheckMismatches: session.PreCheckMismatches ?? [],
                reason: null,
                actor: actor,
                requestedHours: EmergencyWaiverEscalationService.MaxWaiverHours,
                requestedByPhone: link.Phone,
                requestedLocale: link.Locale,
                nowUtc: now,
                ct: ct).ConfigureAwait(false);

            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            DocumentaTelemetry.WhatsAppMedia.Add(1, new KeyValuePair<string, object?>("outcome", "waiver-requested"));
            return WhatsAppPrompts.WaiverRequestedConfirmationText(link.Locale, req);
        }

        if (WhatsAppPrompts.IsWaiverEscalationSkip(text))
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.WaiverSkippedText(link.Locale);
        }

        return await HandleInvalidInputAsync(link, session, now, ct).ConfigureAwait(false);
    }

    private static bool NeedsWaiverEscalation(DocumentPreVerificationResult precheck) =>
        precheck.Mismatches.Count > 0 || precheck.ConfidenceScore < BorderlineConfidenceThreshold;

    private static List<string> BuildEscalationMismatches(DocumentPreVerificationResult precheck)
    {
        if (precheck.Mismatches.Count > 0)
        {
            return precheck.Mismatches.ToList();
        }

        return [$"Low OCR confidence ({Math.Round(precheck.ConfidenceScore * 100)}%)."];
    }

    private async Task<string> HandleInvalidInputAsync(
        WhatsAppContactLink link,
        WhatsAppIngestSession session,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (session.InvalidAttempts >= 1)
        {
            await sessionStore.DeleteAsync(link.Phone, ct).ConfigureAwait(false);
            return WhatsAppPrompts.InvalidCancelledText(link.Locale);
        }

        var updated = session with { InvalidAttempts = session.InvalidAttempts + 1 };
        await sessionStore.SaveAsync(updated, ct).ConfigureAwait(false);
        var prompt = session.Step switch
        {
            WhatsAppSessionStep.AwaitingHintConfirm => WhatsAppPrompts.HintConfirmPrompt(link.Locale, session.SelectedRule!, session.DetectedPeriod),
            WhatsAppSessionStep.AwaitingRule => WhatsAppPrompts.RuleMenuPrompt(link.Locale, session.RuleOptions),
            WhatsAppSessionStep.AwaitingSubject => WhatsAppPrompts.SubjectMenuPrompt(link.Locale, session.SelectedRule!.AppliesTo, session.SubjectOptions),
            WhatsAppSessionStep.AwaitingWaiverEscalation => WhatsAppPrompts.WaiverEscalationRepromptText(link.Locale, session.SelectedRule!),
            _ => WhatsAppPrompts.DatesPrompt(link.Locale, session.SelectedRule!, DefaultPeriod(session, now), session.DetectedExpiryUtc)
        };
        return WhatsAppPrompts.InvalidRepromptPrefix(link.Locale) + prompt;
    }

    private async Task<List<WhatsAppRuleOption>> LoadCandidateRulesAsync(
        WhatsAppContactLink link,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var profiles = await readStore.GetProfilesAsync(link.TenantId, ct).ConfigureAwait(false);
        var workers = await readStore.GetWorkersAsync(link.TenantId, link.ContractorOrgId, ct).ConfigureAwait(false);
        var equipment = await readStore.GetEquipmentAsync(link.TenantId, link.ContractorOrgId, ct).ConfigureAwait(false);
        var creds = await readStore.GetCredentialsAsync(link.TenantId, link.ContractorOrgId, cancellationToken: ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(link.WorkerId))
        {
            var worker = workers.FirstOrDefault(w =>
                string.Equals(w.Id.ToString(), link.WorkerId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(w.DocumentNumber, link.WorkerId, StringComparison.OrdinalIgnoreCase));
            var codes = worker?.AssignedProfileCodes.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            var workerProfiles = codes.Count > 0 ? profiles.Where(p => codes.Contains(p.Code)).ToList() : profiles.ToList();
            var subjId = worker?.Id.ToString() ?? link.WorkerId!;
            return workerProfiles
                .SelectMany(p => p.Rules)
                .Where(r => r.AppliesTo == RuleSubjectScope.Worker)
                .GroupBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
                .Select(g => ToRuleOption(g.First(), !HasValidCred(creds, RuleSubjectScope.Worker, subjId, g.Key, now)))
                .OrderByDescending(r => r.IsPending)
                .ThenBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var assigned = workers.SelectMany(w => w.AssignedProfileCodes)
            .Concat(equipment.SelectMany(e => e.AssignedProfileCodes))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeProfiles = assigned.Count > 0 ? profiles.Where(p => assigned.Contains(p.Code)).ToList() : profiles.ToList();
        if (activeProfiles.Count == 0)
        {
            activeProfiles = profiles.ToList();
        }

        var payment = await paymentEvaluator.EvaluateAsync(link.TenantId, link.ContractorOrgId, asOfUtc: now, ct: ct).ConfigureAwait(false);
        var unsatisfiedOrg = payment.Rules.Where(r => !r.Satisfied).Select(r => r.RuleCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidateDefs = activeProfiles.SelectMany(p => p.Rules)
            .Concat(profiles.SelectMany(p => p.Rules).Where(r => r.AppliesTo == RuleSubjectScope.ContractorOrg));

        return candidateDefs
            .GroupBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var def = g.First();
                var pending = def.AppliesTo switch
                {
                    RuleSubjectScope.ContractorOrg => unsatisfiedOrg.Contains(def.RuleCode)
                        || !HasValidCred(creds, RuleSubjectScope.ContractorOrg, link.ContractorOrgId, def.RuleCode, now),
                    RuleSubjectScope.Worker => workers.Count == 0
                        || workers.Any(w => !HasValidCred(creds, RuleSubjectScope.Worker, w.Id.ToString(), def.RuleCode, now)),
                    _ => equipment.Count == 0
                        || equipment.Any(e => !HasValidCred(creds, RuleSubjectScope.Equipment, e.Id.ToString(), def.RuleCode, now))
                };
                return ToRuleOption(def, pending);
            })
            .OrderByDescending(r => r.IsPending)
            .ThenBy(r => r.AppliesTo)
            .ThenBy(r => r.RuleCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task<List<WhatsAppSubjectOption>> LoadSubjectsAsync(
        WhatsAppContactLink link,
        RuleSubjectScope scope,
        CancellationToken ct)
    {
        if (scope == RuleSubjectScope.Worker)
        {
            var workers = await readStore.GetWorkersAsync(link.TenantId, link.ContractorOrgId, ct).ConfigureAwait(false);
            return workers.Select(w => new WhatsAppSubjectOption(w.Id.ToString(), w.FullName, w.DocumentNumber)).ToList();
        }

        var equip = await readStore.GetEquipmentAsync(link.TenantId, link.ContractorOrgId, ct).ConfigureAwait(false);
        return equip.Select(e => new WhatsAppSubjectOption(e.Id.ToString(), e.Label, e.SerialNumber)).ToList();
    }

    private static WhatsAppSubjectOption? MatchSubject(string? text, IReadOnlyList<WhatsAppSubjectOption> subjects)
    {
        if (WhatsAppPrompts.TryParseChoice(text, subjects.Count, out var idx))
        {
            return subjects[idx];
        }

        var norm = NormalizeCode(text);
        return norm.Length >= 3
            ? subjects.FirstOrDefault(s => NormalizeCode(s.Code).Equals(norm, StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static string NormalizeCode(string? s) =>
        new((s ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private static bool HasValidCred(
        IReadOnlyList<ComplianceCredentialView> creds,
        RuleSubjectScope scope,
        string subjectId,
        string ruleCode,
        DateTimeOffset now) =>
        creds.Any(c =>
            c.SubjectScope == scope
            && string.Equals(c.SubjectId, subjectId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.RuleCode, ruleCode, StringComparison.OrdinalIgnoreCase)
            && c.Status == CredentialStatus.Approved
            && (c.ExpiresAtUtc is null || c.ExpiresAtUtc.Value > now));

    private static WhatsAppRuleOption ToRuleOption(ComplianceRuleDefinition r, bool pending) =>
        new(r.RuleCode, r.DisplayName, r.AppliesTo, r.RequiresExpiryDate, r.Periodicity, pending);

    private static string DefaultPeriod(WhatsAppIngestSession session, DateTimeOffset now) =>
        !string.IsNullOrWhiteSpace(session.DetectedPeriod)
            ? session.DetectedPeriod!
            : ClearanceEvaluator.GetRequiredMonthlyPeriod(now);
}
