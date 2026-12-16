using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using FitLifeDigital.Web.Models;
using Microsoft.IdentityModel.Tokens;

namespace FitLifeDigital.Web.Services;

public class FitLifeStateService
{
    public static readonly Guid SaraTrainerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TheisMemberId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid MikkelMemberId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static readonly CultureInfo DaDk = CultureInfo.GetCultureInfo("da-DK");

    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;

    public event Action? OnChange;

    public DemoViewMode CurrentViewMode { get; private set; } = DemoViewMode.SplitScreen;
    public string ActiveMemberScreen { get; private set; } = "home"; // "home", "restart", "consent", "points"
    public MemberPlanState TheisPlanState { get; private set; } = MemberPlanState.Active;

    // Live-status for samtlige 5 microservices
    public bool IdentityServiceLive { get; private set; }
    public bool MemberServiceLive { get; private set; }
    public bool ActivityServiceLive { get; private set; }
    public bool FollowUpServiceLive { get; private set; }
    public bool TrainingPlanServiceLive { get; private set; }

    public int LiveServicesCount =>
        (IdentityServiceLive ? 1 : 0) +
        (MemberServiceLive ? 1 : 0) +
        (ActivityServiceLive ? 1 : 0) +
        (FollowUpServiceLive ? 1 : 0) +
        (TrainingPlanServiceLive ? 1 : 0);

    public bool IsRoutedViaGateway =>
        MemberBase.Contains("api-gateway", StringComparison.OrdinalIgnoreCase) ||
        MemberBase.Contains(":8000", StringComparison.OrdinalIgnoreCase);

    public string? CurrentLoggedInUser { get; private set; } = "Sara Holm (trainer1) + Theis (member1)";
    public string? ActiveTrainerJwt { get; private set; }
    public string? ActiveTheisJwt { get; private set; }
    public string? ActiveMikkelJwt { get; private set; }
    public string? LastPlanSyncFeedback { get; private set; }
    public string? LastRabbitMqFeedback { get; private set; }

    public int ReturnedAfterNudgeCount { get; private set; } = 0;

    // Kun rigtige seeded medlemmer fra MemberService (PostgreSQL) & IdentityService — ingen 404-medlemmer
    public List<InactiveCaseItem> InactiveCases { get; } =
    [
        new InactiveCaseItem
        {
            MemberId = TheisMemberId,
            Initials = "TN",
            FullName = "Theis Nørgaard",
            MemberSince = "Medlem siden marts 2025 · Plan: 4 pas om ugen · center, hjemme og ude",
            InactiveDays = 14,
            ReasonSummary = "Travl periode på arbejdet",
            LastWorkoutText = "Fuld krop med dig · for 14 dage siden",
            HasConsent = true,
            IsActiveMembership = true,
            Status = "Ny",
            WeeklyWorkouts = [4, 3, 4, 2, 0, 0],
            TrainingPlanName = "Styrke & Genstart",
            TrainingPlanStatus = "Active"
        },
        new InactiveCaseItem
        {
            MemberId = MikkelMemberId,
            Initials = "MK",
            FullName = "Mikkel",
            MemberSince = "Medlem siden august 2024 · Plan: 3 pas om ugen · fysisk arbejde",
            InactiveDays = 16,
            ReasonSummary = "Kom bagud og opgav planen",
            LastWorkoutText = "Styrke overkrop · for 16 dage siden",
            HasConsent = false,
            IsActiveMembership = true,
            Status = "Ny",
            WeeklyWorkouts = [3, 3, 2, 1, 0, 0],
            TrainingPlanName = "Basis styrke",
            TrainingPlanStatus = "Active"
        }
    ];

    public List<TrainingPlanApiDto> LiveTrainingPlans { get; private set; } = [];

    public List<DailySessionItem> TodaySessions { get; } =
    [
        new("07.00", "Mette Kjær", "Styrke · overkrop", "Gennemført"),
        new("12.30", "Kasper Vind", "Fuld krop", "Nu", IsLiveNow: true),
        new("15.00", "Nadia Saleh", "Mobilitet", "Booket"),
        new("17.30", "Theis Nørgaard", "Genstart · teknik & plan", "Booket")
    ];

    public List<RestartWorkoutItem> RestartWeekProposal { get; } =
    [
        new("MAN", "Let fuld krop", "30 min · i centret", "3 øvelser · Squat 3×8, Bænkpres 3×8, Roning 3×10 — fokus på at komme godt i gang uden ømhed."),
        new("ONS", "Gåtur eller løb", "25 min · ude fra døren", "Roligt tempo hvor du kan tale undervejs. Registreres i app eller fra dit ur."),
        new("LØR", "Styrke maskiner", "35 min · i dit tempo", "4 maskiner · Benpres 3×10, Træk til bryst 3×10, Skulderpres 3×10, Core 2×30 sek.")
    ];

    public FitLifeStateService(IHttpClientFactory httpFactory, IConfiguration config)
    {
        _httpFactory = httpFactory;
        _config = config;
    }

    private string IdentityBase => _config["Services:Identity"] ?? "http://localhost:5058";
    private string MemberBase => _config["Services:Member"] ?? "http://localhost:5057";
    private string FollowUpBase => _config["Services:FollowUp"] ?? "http://localhost:5039";
    private string TrainingPlanBase => _config["Services:TrainingPlan"] ?? "http://localhost:5065";
    private string ActivityBase
    {
        get
        {
            var configured = _config["Services:Activity"];
            if (IsRoutedViaGateway &&
                (string.IsNullOrWhiteSpace(configured) ||
                 configured.Contains("localhost", StringComparison.OrdinalIgnoreCase)))
            {
                return MemberBase;
            }
            return configured ?? "http://localhost:5222";
        }
    }

    public InactiveCaseItem TheisCase => InactiveCases.First(c => c.MemberId == TheisMemberId);

    public int NeedsNudgeCount => InactiveCases.Count(c => c.Status is "Ny" or "Skub sendt");

    public int SentNudgesCount => InactiveCases.Count(c => !string.IsNullOrWhiteSpace(c.NudgeMessage));

    public string TodayDanishDate
    {
        get
        {
            var raw = DateTime.Now.ToString("dddd d. MMMM", DaDk);
            return string.IsNullOrEmpty(raw) ? raw : char.ToUpper(raw[0], DaDk) + raw[1..];
        }
    }

    public string CurrentMonthDanish => DateTime.Now.ToString("MMMM", DaDk);

    public void SetViewMode(DemoViewMode mode)
    {
        CurrentViewMode = mode;
        NotifyStateChanged();
    }

    public void SetMemberScreen(string screen)
    {
        ActiveMemberScreen = screen;
        NotifyStateChanged();
    }

    public async Task RefreshFromServicesAsync()
    {
        await Task.WhenAll(
            RefreshMemberServiceAsync(),
            ProbeIdentityServiceAsync(),
            RefreshFollowUpServiceAsync(),
            RefreshTrainingPlanServiceAsync(),
            ProbeActivityServiceAsync());

        NotifyStateChanged();
    }

    private async Task RefreshMemberServiceAsync()
    {
        try
        {
            var token = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var client = CreateAuthorizedClient(token, 2.5);

            var listResp = await client.GetAsync($"{MemberBase}/api/trainers/{SaraTrainerId}/members");
            if (listResp.IsSuccessStatusCode)
            {
                var members = await listResp.Content.ReadFromJsonAsync<List<MemberApiDto>>() ?? [];
                MemberServiceLive = true;

                foreach (var m in members)
                {
                    var existing = InactiveCases.FirstOrDefault(c => c.MemberId == m.Id);
                    if (existing is not null)
                    {
                        existing.HasConsent = m.HasConsent;
                    }
                    else
                    {
                        InactiveCases.Add(new InactiveCaseItem
                        {
                            MemberId = m.Id,
                            Initials = MakeInitials(m.Name),
                            FullName = m.Name,
                            MemberSince = "Hentet live fra MemberService (PostgreSQL)",
                            InactiveDays = 14,
                            ReasonSummary = "Registreret medlem",
                            LastWorkoutText = "Ingen nylig aktivitet",
                            HasConsent = m.HasConsent,
                            IsActiveMembership = true,
                            Status = "Ny",
                            WeeklyWorkouts = [2, 2, 1, 0, 0, 0]
                        });
                    }
                }

                // Hent 2012-medlemsstatus via Anti-Corruption Layer for Theis & Mikkel
                foreach (var item in InactiveCases)
                {
                    var statusResp = await client.GetAsync($"{MemberBase}/api/members/{item.MemberId}/membership-status");
                    if (statusResp.IsSuccessStatusCode)
                    {
                        var statusDto = await statusResp.Content.ReadFromJsonAsync<MembershipStatusApiDto>();
                        if (statusDto is not null)
                        {
                            item.IsActiveMembership = statusDto.IsActive;
                        }
                    }
                }
            }
            else
            {
                MemberServiceLive = false;
            }
        }
        catch
        {
            MemberServiceLive = false;
        }
    }

    private async Task ProbeIdentityServiceAsync()
    {
        try
        {
            var idClient = _httpFactory.CreateClient();
            idClient.Timeout = TimeSpan.FromSeconds(2);
            var probe = await idClient.PostAsJsonAsync($"{IdentityBase}/auth/login", new LoginRequestDto("", ""));
            IdentityServiceLive = (int)probe.StatusCode > 0;
        }
        catch
        {
            IdentityServiceLive = false;
        }
    }

    private async Task RefreshFollowUpServiceAsync()
    {
        try
        {
            var token = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var client = CreateAuthorizedClient(token, 2.5);
            var resp = await client.GetAsync($"{FollowUpBase}/api/followups/trainer/{SaraTrainerId}");
            if (resp.IsSuccessStatusCode)
            {
                FollowUpServiceLive = true;
                var cases = await resp.Content.ReadFromJsonAsync<List<FollowUpCaseApiDto>>() ?? [];
                foreach (var c in cases)
                {
                    var item = InactiveCases.FirstOrDefault(x => x.MemberId == c.MemberId);
                    if (item is not null)
                    {
                        item.BackendCaseId = c.Id;
                        if (c.InactiveDays > 0) item.InactiveDays = c.InactiveDays;
                        if (!string.IsNullOrWhiteSpace(c.NudgeMessage) && string.IsNullOrWhiteSpace(item.NudgeMessage))
                        {
                            item.NudgeMessage = c.NudgeMessage;
                            if (item.Status == "Ny") item.Status = "Skub sendt";
                        }
                    }
                }
            }
            else
            {
                FollowUpServiceLive = false;
            }
        }
        catch
        {
            FollowUpServiceLive = false;
        }
    }

    private async Task RefreshTrainingPlanServiceAsync()
    {
        try
        {
            var token = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var client = CreateAuthorizedClient(token, 2.5);
            var resp = await client.GetAsync($"{TrainingPlanBase}/api/trainingplans?memberId={TheisMemberId}");
            if (resp.IsSuccessStatusCode)
            {
                TrainingPlanServiceLive = true;
                var plans = await resp.Content.ReadFromJsonAsync<List<TrainingPlanApiDto>>() ?? [];
                LiveTrainingPlans = plans;

                var latest = plans.LastOrDefault();
                if (latest is not null)
                {
                    TheisCase.TrainingPlanId = latest.Id;
                    TheisCase.TrainingPlanName = latest.Name;
                    TheisCase.TrainingPlanStatus = latest.Status;

                    if (latest.Status.Equals("Paused", StringComparison.OrdinalIgnoreCase))
                    {
                        TheisPlanState = MemberPlanState.Paused;
                        TheisCase.Status = "På pause";
                    }
                }
            }
            else
            {
                TrainingPlanServiceLive = false;
            }
        }
        catch
        {
            TrainingPlanServiceLive = false;
        }
    }

    private async Task ProbeActivityServiceAsync()
    {
        try
        {
            var token = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var client = CreateAuthorizedClient(token, 2.5);
            var resp = await client.GetAsync($"{ActivityBase}/members/{TheisMemberId}/status");
            if (resp.IsSuccessStatusCode)
            {
                ActivityServiceLive = true;
                var dto = await resp.Content.ReadFromJsonAsync<ActivityStatusApiDto>();
                if (dto is not null && dto.DaysSinceLastActivity > 0)
                {
                    TheisCase.InactiveDays = dto.DaysSinceLastActivity;
                }
            }
            else
            {
                ActivityServiceLive = false;
            }
        }
        catch
        {
            ActivityServiceLive = false;
        }
    }

    public async Task<(bool Success, string Message)> LoginAsync(string username, string password)
    {
        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            var response = await client.PostAsJsonAsync($"{IdentityBase}/auth/login", new LoginRequestDto(username, password));

            if (response.IsSuccessStatusCode)
            {
                var login = await response.Content.ReadFromJsonAsync<LoginResponseDto>();
                if (login is not null)
                {
                    IdentityServiceLive = true;
                    if (login.Role.Equals("trainer", StringComparison.OrdinalIgnoreCase))
                    {
                        ActiveTrainerJwt = login.Token;
                        CurrentLoggedInUser = $"Sara Holm ({username} · JWT fra IdentityService)";
                        CurrentViewMode = DemoViewMode.TrainerPortal;
                    }
                    else if (username.Equals("member2", StringComparison.OrdinalIgnoreCase))
                    {
                        ActiveMikkelJwt = login.Token;
                        CurrentLoggedInUser = $"Mikkel ({username} · JWT fra IdentityService)";
                        CurrentViewMode = DemoViewMode.MemberApp;
                    }
                    else
                    {
                        ActiveTheisJwt = login.Token;
                        CurrentLoggedInUser = $"Theis Nørgaard ({username} · JWT fra IdentityService)";
                        CurrentViewMode = DemoViewMode.MemberApp;
                    }

                    await RefreshFromServicesAsync();
                    return (true, "Logget ind med ægte JWT fra IdentityService!");
                }
            }
            else if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                IdentityServiceLive = true;
                return (false, "Forkert brugernavn eller adgangskode (401 fra IdentityService).");
            }
        }
        catch
        {
            IdentityServiceLive = false;
        }

        // PoC fallback hvis IdentityService ikke er startet lokalt endnu
        if (username.Equals("trainer1", StringComparison.OrdinalIgnoreCase) && password == "Trainer123!")
        {
            ActiveTrainerJwt = CreateDevJwt(SaraTrainerId, "trainer");
            CurrentLoggedInUser = "Sara Holm (trainer1 · lokal dev-JWT)";
            CurrentViewMode = DemoViewMode.TrainerPortal;
            await RefreshFromServicesAsync();
            return (true, "Logget ind som Sara (lokal dev-JWT – IdentityService offline).");
        }

        if (username.Equals("member1", StringComparison.OrdinalIgnoreCase) && password == "Member123!")
        {
            ActiveTheisJwt = CreateDevJwt(TheisMemberId, "member");
            CurrentLoggedInUser = "Theis Nørgaard (member1 · lokal dev-JWT)";
            CurrentViewMode = DemoViewMode.MemberApp;
            await RefreshFromServicesAsync();
            return (true, "Logget ind som Theis (lokal dev-JWT – IdentityService offline).");
        }

        return (false, "Ukendt bruger. Prøv trainer1 / Trainer123! eller member1 / Member123!.");
    }

    public async Task<bool> SetTheisConsentAsync(bool shareActivity)
    {
        TheisCase.HasConsent = shareActivity;

        try
        {
            var token = await GetValidTokenAsync(TheisMemberId, "member");
            var client = CreateAuthorizedClient(token, 3);
            var resp = await client.PutAsJsonAsync(
                $"{MemberBase}/api/members/{TheisMemberId}/consent",
                new ConsentApiRequest(shareActivity));

            MemberServiceLive = resp.IsSuccessStatusCode;
        }
        catch
        {
            MemberServiceLive = false;
        }

        NotifyStateChanged();
        return MemberServiceLive;
    }

    public async Task<(bool Ok, string Message)> SimulateInactivityViaRabbitMqAsync(Guid memberId)
    {
        var item = InactiveCases.FirstOrDefault(c => c.MemberId == memberId);
        if (item is null)
            return (false, "Ukendt medlem.");

        try
        {
            // 1. Registrér en 16 dage gammel aktivitet som medlemmet i ActivityService (frisk JWT fra IdentityService)
            var memberToken = await GetValidTokenAsync(memberId, "member");
            var memberClient = CreateAuthorizedClient(memberToken, 3);

            var sixteenDaysAgo = DateTime.UtcNow.AddDays(-16);
            var postResp = await memberClient.PostAsJsonAsync(
                $"{ActivityBase}/activities",
                new RegisterActivityApiRequest(memberId, "Løb (simuleret ur-synk)", sixteenDaysAgo));

            if (!postResp.IsSuccessStatusCode)
            {
                ActivityServiceLive = false;
                LastRabbitMqFeedback = $"ActivityService svarede {(int)postResp.StatusCode}.";
                NotifyStateChanged();
                return (false, LastRabbitMqFeedback);
            }

            // 2. Spørg på inaktivitetsstatus som træner → udløser MedlemBlevInaktiv over RabbitMQ
            var trainerToken = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var trainerClient = CreateAuthorizedClient(trainerToken, 3);
            var statusResp = await trainerClient.GetAsync($"{ActivityBase}/members/{memberId}/status");
            ActivityServiceLive = statusResp.IsSuccessStatusCode;

            var statusDto = statusResp.IsSuccessStatusCode
                ? await statusResp.Content.ReadFromJsonAsync<ActivityStatusApiDto>()
                : null;

            item.InactiveDays = statusDto?.DaysSinceLastActivity ?? 16;
            item.Status = "Ny";

            // 3. Giv RabbitMQ-consumeren i FollowUpService et kort øjeblik og hent oprettet sag
            await Task.Delay(900);
            await RefreshFollowUpServiceAsync();

            if (!item.HasConsent)
            {
                LastRabbitMqFeedback =
                    $"ActivityService sendte MedlemBlevInaktiv ({item.InactiveDays} dage) til RabbitMQ — FollowUpService slog samtykke op i MemberService og afviste deling (Princip 3: {item.FullName} har ikke samtykke).";
            }
            else
            {
                LastRabbitMqFeedback =
                    $"Live E2E: ActivityService registrerede {item.InactiveDays} dages inaktivitet → RabbitMQ (medlem-blev-inaktiv) → FollowUpService verificerede samtykke i MemberService og oprettede sag til Sara!";
            }

            NotifyStateChanged();
            return (true, LastRabbitMqFeedback);
        }
        catch (Exception ex)
        {
            ActivityServiceLive = false;
            LastRabbitMqFeedback = $"Kunne ikke nå ActivityService/RabbitMQ ({ex.Message}).";
            NotifyStateChanged();
            return (false, LastRabbitMqFeedback);
        }
    }

    public async Task<(bool SavedToBackend, string Message)> SendNudgeAsync(Guid memberId, string personalMessage, bool createRestartPlan = false)
    {
        if (string.IsNullOrWhiteSpace(personalMessage))
            return (false, "Beskeden må ikke være tom.");

        var item = InactiveCases.FirstOrDefault(c => c.MemberId == memberId);
        if (item is null)
            return (false, "Medlem blev ikke fundet.");

        item.NudgeMessage = personalMessage.Trim();
        item.Status = "Skub sendt";
        var savedFollowUp = false;
        var savedPlan = false;

        // 1. Opret/opdatér sag i FollowUpService via API-Gateway
        try
        {
            var token = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var client = CreateAuthorizedClient(token, 3);

            Guid? caseId = item.BackendCaseId;
            if (caseId is null)
            {
                var createResp = await client.PostAsJsonAsync(
                    $"{FollowUpBase}/api/followups/inactive",
                    new { MemberId = item.MemberId, InactiveDays = item.InactiveDays });

                if (createResp.IsSuccessStatusCode)
                {
                    FollowUpServiceLive = true;
                    var created = await createResp.Content.ReadFromJsonAsync<FollowUpCaseApiDto>();
                    caseId = created?.Id;
                    item.BackendCaseId = caseId;
                }
                else if (createResp.StatusCode == HttpStatusCode.BadRequest)
                {
                    // Manglende samtykke i MemberService (Princip 3)
                    FollowUpServiceLive = true;
                }
            }

            if (caseId is not null)
            {
                var nudgeResp = await client.PostAsJsonAsync(
                    $"{FollowUpBase}/api/followups/{caseId}/nudge",
                    new { Message = item.NudgeMessage });

                if (nudgeResp.IsSuccessStatusCode)
                {
                    FollowUpServiceLive = true;
                    savedFollowUp = true;
                }
            }
        }
        catch
        {
            FollowUpServiceLive = false;
        }

        // 2. Hvis træneren valgte "Lav genstartsuge", opret rigtig genstartsplan i TrainingPlanService (PostgreSQL)
        if (createRestartPlan)
        {
            savedPlan = await EnsureTrainingPlanExistsAsync(item, "Genstartsuge (3 lette pas)", forceCreateNew: true);
        }

        if (memberId == TheisMemberId)
        {
            ActiveMemberScreen = "restart";
        }

        NotifyStateChanged();

        if (!item.HasConsent)
            return (savedFollowUp, $"Personligt skub sendt til {item.FullName} (bemærk: uden urdata-samtykke oprettes ingen automatisk sag i FollowUpService).");

        if (createRestartPlan && savedPlan)
            return (true, $"Genstartsuge gemt i TrainingPlanService (PostgreSQL) og skub sendt til {item.FullName} via FollowUpService!");

        return savedFollowUp
            ? (true, $"Skub gemt i FollowUpService og sendt til {item.FullName}!")
            : (false, $"Skub sendt i demo-state til {item.FullName}.");
    }

    public async Task<bool> CreateRestartPlanForMemberAsync(InactiveCaseItem item)
    {
        var ok = await EnsureTrainingPlanExistsAsync(item, "Genstartsuge (3 lette pas)", forceCreateNew: true);
        NotifyStateChanged();
        return ok;
    }

    public async Task AcceptRestartWeekAsync()
    {
        var saved = false;
        try
        {
            // Hvis Theis har en pauset plan i TrainingPlanService → genoptag den (POST /resume), ellers opret ny genstartsuge
            if (TheisCase.TrainingPlanId is Guid existingId &&
                TheisCase.TrainingPlanStatus.Equals("Paused", StringComparison.OrdinalIgnoreCase))
            {
                var memberToken = await GetValidTokenAsync(TheisMemberId, "member");
                var memberClient = CreateAuthorizedClient(memberToken, 3);
                var resumeResp = await memberClient.PostAsync($"{TrainingPlanBase}/api/trainingplans/{existingId}/resume", null);
                if (resumeResp.IsSuccessStatusCode)
                {
                    var updated = await resumeResp.Content.ReadFromJsonAsync<TrainingPlanApiDto>();
                    if (updated is not null)
                    {
                        TheisCase.TrainingPlanStatus = updated.Status;
                        TheisCase.TrainingPlanName = updated.Name;
                    }
                    TrainingPlanServiceLive = true;
                    saved = true;
                }
            }
            else
            {
                saved = await EnsureTrainingPlanExistsAsync(TheisCase, "Genstartsuge (3 lette pas)", forceCreateNew: false);
            }
        }
        catch
        {
            TrainingPlanServiceLive = false;
        }

        TheisPlanState = MemberPlanState.RestartAccepted;
        TheisCase.TrainingPlanStatus = "Active";
        if (TheisCase.Status != "Genstartet")
        {
            TheisCase.Status = "Genstartet";
            ReturnedAfterNudgeCount = Math.Min(InactiveCases.Count, ReturnedAfterNudgeCount + 1);
        }

        LastPlanSyncFeedback = saved
            ? "Gemt i TrainingPlanService (PostgreSQL) — status er nu Aktiv!"
            : "Opdateret lokalt (TrainingPlanService offline).";

        await RefreshTrainingPlanServiceAsync();
        NotifyStateChanged();
    }

    public async Task PauseTheisPlanAsync()
    {
        var saved = false;
        try
        {
            var hasPlan = await EnsureTrainingPlanExistsAsync(TheisCase, TheisCase.TrainingPlanName ?? "Genstartsuge (3 lette pas)", forceCreateNew: false);
            if (hasPlan && TheisCase.TrainingPlanId is Guid planId)
            {
                var memberToken = await GetValidTokenAsync(TheisMemberId, "member");
                var memberClient = CreateAuthorizedClient(memberToken, 3);
                var pauseResp = await memberClient.PostAsync($"{TrainingPlanBase}/api/trainingplans/{planId}/pause", null);
                if (pauseResp.IsSuccessStatusCode || pauseResp.StatusCode == HttpStatusCode.Conflict)
                {
                    TrainingPlanServiceLive = true;
                    saved = true;
                }
            }
        }
        catch
        {
            TrainingPlanServiceLive = false;
        }

        TheisPlanState = MemberPlanState.Paused;
        TheisCase.TrainingPlanStatus = "Paused";
        TheisCase.Status = "På pause";

        LastPlanSyncFeedback = saved
            ? "Pause gemt i TrainingPlanService (PostgreSQL) — du mister hverken point eller streak."
            : "Sat på pause i demo-state (TrainingPlanService offline).";

        await RefreshTrainingPlanServiceAsync();
        NotifyStateChanged();
    }

    private async Task<bool> EnsureTrainingPlanExistsAsync(InactiveCaseItem item, string planName, bool forceCreateNew)
    {
        if (!forceCreateNew && item.TrainingPlanId is not null)
            return TrainingPlanServiceLive;

        try
        {
            var trainerToken = await GetValidTokenAsync(SaraTrainerId, "trainer");
            var trainerClient = CreateAuthorizedClient(trainerToken, 3);
            var req = new CreateTrainingPlanApiRequest(
                item.MemberId,
                planName,
                [
                    new ExerciseApiDto("Let fuld krop (Squat & Roning)", 3, 8),
                    new ExerciseApiDto("Gåtur eller roligt løb", 1, 25),
                    new ExerciseApiDto("Styrke maskiner", 3, 10)
                ]);

            var createResp = await trainerClient.PostAsJsonAsync($"{TrainingPlanBase}/api/trainingplans", req);
            if (!createResp.IsSuccessStatusCode)
            {
                TrainingPlanServiceLive = false;
                return false;
            }

            var created = await createResp.Content.ReadFromJsonAsync<TrainingPlanApiDto>();
            if (created is null) return false;

            // Tildel Sara som træner på planen så både Sara og medlemmet har adgang
            await trainerClient.PutAsJsonAsync(
                $"{TrainingPlanBase}/api/trainingplans/{created.Id}/trainer",
                new AssignTrainerApiRequest(SaraTrainerId));

            item.TrainingPlanId = created.Id;
            item.TrainingPlanName = created.Name;
            item.TrainingPlanStatus = created.Status;
            TrainingPlanServiceLive = true;

            if (item.MemberId == TheisMemberId)
            {
                await RefreshTrainingPlanServiceAsync();
            }

            return true;
        }
        catch
        {
            TrainingPlanServiceLive = false;
            return false;
        }
    }

    public void ResetDemoFlow()
    {
        TheisPlanState = MemberPlanState.Active;
        TheisCase.Status = "Ny";
        TheisCase.NudgeMessage = null;
        TheisCase.BackendCaseId = null;
        LastPlanSyncFeedback = null;
        LastRabbitMqFeedback = null;
        ReturnedAfterNudgeCount = 0;
        ActiveMemberScreen = "home";
        NotifyStateChanged();
    }

    private async Task<string> GetValidTokenAsync(Guid userId, string role)
    {
        var cached = role.Equals("trainer", StringComparison.OrdinalIgnoreCase)
            ? ActiveTrainerJwt
            : userId == MikkelMemberId
                ? ActiveMikkelJwt
                : ActiveTheisJwt;

        if (!string.IsNullOrWhiteSpace(cached) && !IsTokenExpired(cached))
            return cached;

        // Hent et frisk, ægte JWT direkte fra IdentityService (undgår udløbne tokens efter 60 min)
        var (demoUser, demoPass) = role.Equals("trainer", StringComparison.OrdinalIgnoreCase)
            ? ("trainer1", "Trainer123!")
            : userId == MikkelMemberId
                ? ("member2", "Member123!")
                : ("member1", "Member123!");

        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(2.5);
            var resp = await client.PostAsJsonAsync($"{IdentityBase}/auth/login", new LoginRequestDto(demoUser, demoPass));
            if (resp.IsSuccessStatusCode)
            {
                var login = await resp.Content.ReadFromJsonAsync<LoginResponseDto>();
                if (!string.IsNullOrWhiteSpace(login?.Token))
                {
                    IdentityServiceLive = true;
                    if (role.Equals("trainer", StringComparison.OrdinalIgnoreCase))
                        ActiveTrainerJwt = login.Token;
                    else if (userId == MikkelMemberId)
                        ActiveMikkelJwt = login.Token;
                    else
                        ActiveTheisJwt = login.Token;

                    return login.Token;
                }
            }
        }
        catch
        {
            // Fallback til lokal dev-JWT hvis IdentityService ikke er tilgængelig
        }

        return CreateDevJwt(userId, role);
    }

    private static bool IsTokenExpired(string jwt)
    {
        try
        {
            var handler = new JwtSecurityTokenHandler();
            var parsed = handler.ReadJwtToken(jwt);
            return parsed.ValidTo <= DateTime.UtcNow.AddMinutes(1);
        }
        catch
        {
            return true;
        }
    }

    private HttpClient CreateAuthorizedClient(string jwt, double timeoutSeconds)
    {
        var client = _httpFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return client;
    }

    private static string MakeInitials(string name)
    {
        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "?";
        if (parts.Length == 1) return parts[0][..Math.Min(2, parts[0].Length)].ToUpperInvariant();
        return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
    }

    // PoC demo-hjælpemetode til Split-Screen uden login. I produktion udstedes JWT udelukkende af IdentityService.
    private string CreateDevJwt(Guid userId, string role)
    {
        var key = _config["Jwt:Key"] ?? "FitlifeDigital-Dev-Secret-Key-2026-Min32Chars!";
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new Claim(ClaimTypes.Role, role)
        };
        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)),
            SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"] ?? "FitlifeIdentity",
            audience: _config["Jwt:Audience"] ?? "FitlifeDigital",
            claims: claims,
            expires: DateTime.UtcNow.AddHours(2),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private void NotifyStateChanged() => OnChange?.Invoke();
}
