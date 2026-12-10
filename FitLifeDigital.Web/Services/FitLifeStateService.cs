using System.IdentityModel.Tokens.Jwt;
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

    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;

    public event Action? OnChange;

    public DemoViewMode CurrentViewMode { get; private set; } = DemoViewMode.SplitScreen;
    public string ActiveMemberScreen { get; private set; } = "home"; // "home", "restart", "consent", "points"
    public MemberPlanState TheisPlanState { get; private set; } = MemberPlanState.Active;

    public bool MemberServiceLive { get; private set; }
    public bool IdentityServiceLive { get; private set; }
    public string? CurrentLoggedInUser { get; private set; } = "Sara Holm (trainer1) + Theis (member1)";
    public string? ActiveTrainerJwt { get; private set; }
    public string? ActiveTheisJwt { get; private set; }

    public int ReturnedAfterNudgeCount { get; private set; } = 1;

    public List<InactiveCaseItem> InactiveCases { get; } =
    [
        new InactiveCaseItem
        {
            MemberId = Guid.Parse("44444444-4444-4444-4444-444444444444"),
            Initials = "MT",
            FullName = "Mads Thomsen",
            MemberSince = "Medlem siden august 2024 · Plan: 3 pas om ugen · i centret",
            InactiveDays = 16,
            ReasonSummary = "Har ikke åbnet appen",
            LastWorkoutText = "Styrke overkrop · 10. november",
            HasConsent = false,
            Status = "Ny",
            WeeklyWorkouts = [3, 3, 2, 1, 0, 0]
        },
        new InactiveCaseItem
        {
            MemberId = Guid.Parse("55555555-5555-5555-5555-555555555555"),
            Initials = "EL",
            FullName = "Emma Lund",
            MemberSince = "Medlem siden januar 2025 · Plan: 3 pas om ugen · center og løb",
            InactiveDays = 15,
            ReasonSummary = "Sprang 3 pas over",
            LastWorkoutText = "Løb 5 km · 11. november",
            HasConsent = true,
            Status = "Skub sendt",
            NudgeMessage = "Hej Emma – håber alt er vel! Sig til hvis vi skal justere ugens pas.",
            WeeklyWorkouts = [3, 4, 3, 2, 0, 0]
        },
        new InactiveCaseItem
        {
            MemberId = TheisMemberId,
            Initials = "TN",
            FullName = "Theis Nørgaard",
            MemberSince = "Medlem siden marts 2025 · Plan: 4 pas om ugen · center, hjemme og ude",
            InactiveDays = 14,
            ReasonSummary = "Travl periode på arbejdet",
            LastWorkoutText = "Fuld krop med dig · 12. november",
            HasConsent = true,
            IsActiveMembership = true,
            Status = "Ny",
            WeeklyWorkouts = [4, 3, 4, 2, 0, 0]
        }
    ];

    public List<DailySessionItem> TodaySessions { get; } =
    [
        new("07.00", "Mette Kjær", "Styrke · overkrop", "Gennemført"),
        new("12.30", "Kasper Vind", "Fuld krop", "Nu", IsLiveNow: true),
        new("15.00", "Nadia Saleh", "Mobilitet", "Booket"),
        new("17.30", "Ali Hassan", "Løbeteknik · ude", "Booket")
    ];

    public List<RestartWorkoutItem> RestartWeekProposal { get; } =
    [
        new("MAN", "Let fuld krop", "30 min · i centret"),
        new("ONS", "Gåtur eller løb", "25 min · ude fra døren"),
        new("LØR", "Styrke maskiner", "35 min · i dit tempo")
    ];

    public FitLifeStateService(IHttpClientFactory httpFactory, IConfiguration config)
    {
        _httpFactory = httpFactory;
        _config = config;
    }

    public InactiveCaseItem TheisCase => InactiveCases.First(c => c.MemberId == TheisMemberId);

    public int NeedsNudgeCount => InactiveCases.Count(c => c.Status is "Ny" or "Skub sendt");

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
        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(2.5);
            var memberBase = _config["Services:Member"] ?? "http://localhost:5057";
            var token = ActiveTrainerJwt ?? CreateDevJwt(SaraTrainerId, "trainer");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var memberResp = await client.GetAsync($"{memberBase}/api/members/{TheisMemberId}");
            if (memberResp.IsSuccessStatusCode)
            {
                var dto = await memberResp.Content.ReadFromJsonAsync<MemberApiDto>();
                if (dto is not null)
                {
                    TheisCase.HasConsent = dto.HasConsent;
                    MemberServiceLive = true;
                }

                var statusResp = await client.GetAsync($"{memberBase}/api/members/{TheisMemberId}/membership-status");
                if (statusResp.IsSuccessStatusCode)
                {
                    var statusDto = await statusResp.Content.ReadFromJsonAsync<MembershipStatusApiDto>();
                    if (statusDto is not null)
                    {
                        TheisCase.IsActiveMembership = statusDto.IsActive;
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

        // Tjek også om IdentityService kører
        try
        {
            var idClient = _httpFactory.CreateClient();
            idClient.Timeout = TimeSpan.FromSeconds(1.5);
            var idBase = _config["Services:Identity"] ?? "http://localhost:5255";
            var probe = await idClient.PostAsJsonAsync($"{idBase}/auth/login", new LoginRequestDto("", ""));
            IdentityServiceLive = (int)probe.StatusCode > 0;
        }
        catch
        {
            IdentityServiceLive = false;
        }

        NotifyStateChanged();
    }

    public async Task<(bool Success, string Message)> LoginAsync(string username, string password)
    {
        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            var idBase = _config["Services:Identity"] ?? "http://localhost:5255";
            var response = await client.PostAsJsonAsync($"{idBase}/auth/login", new LoginRequestDto(username, password));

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
            else if ((int)response.StatusCode == 401)
            {
                IdentityServiceLive = true;
                return (false, "Forkert brugernavn eller adgangskode (401 fra IdentityService).");
            }
        }
        catch
        {
            IdentityServiceLive = false;
        }

        // Fallback til lokal dev-JWT hvis IdentityService ikke er startet på port 5255 endnu
        if (username.Equals("trainer1", StringComparison.OrdinalIgnoreCase) && password == "Trainer123!")
        {
            ActiveTrainerJwt = CreateDevJwt(SaraTrainerId, "trainer");
            CurrentLoggedInUser = "Sara Holm (trainer1 · lokal dev-JWT)";
            CurrentViewMode = DemoViewMode.TrainerPortal;
            await RefreshFromServicesAsync();
            return (true, "Logget ind som Sara (lokal dev-JWT – start IdentityService på :5255 for live login).");
        }

        if (username.Equals("member1", StringComparison.OrdinalIgnoreCase) && password == "Member123!")
        {
            ActiveTheisJwt = CreateDevJwt(TheisMemberId, "member");
            CurrentLoggedInUser = "Theis Nørgaard (member1 · lokal dev-JWT)";
            CurrentViewMode = DemoViewMode.MemberApp;
            await RefreshFromServicesAsync();
            return (true, "Logget ind som Theis (lokal dev-JWT – start IdentityService på :5255 for live login).");
        }

        return (false, "Ukendt bruger. Prøv trainer1 / Trainer123! eller member1 / Member123!.");
    }

    public async Task<bool> SetTheisConsentAsync(bool shareActivity)
    {
        TheisCase.HasConsent = shareActivity;

        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(3);
            var memberBase = _config["Services:Member"] ?? "http://localhost:5057";
            var token = ActiveTheisJwt ?? CreateDevJwt(TheisMemberId, "member");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            var resp = await client.PutAsJsonAsync(
                $"{memberBase}/api/members/{TheisMemberId}/consent",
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

    public async Task SendNudgeAsync(Guid memberId, string personalMessage)
    {
        if (string.IsNullOrWhiteSpace(personalMessage))
            return;

        var item = InactiveCases.FirstOrDefault(c => c.MemberId == memberId);
        if (item is null) return;

        item.NudgeMessage = personalMessage.Trim();
        item.Status = "Skub sendt";

        // Forsøg også at registrere og sende via FollowUpService hvis den kører
        try
        {
            var client = _httpFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(2);
            var token = ActiveTrainerJwt ?? CreateDevJwt(SaraTrainerId, "trainer");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            var followUpBase = _config["Services:FollowUp"] ?? "http://localhost:5180";
            var createResp = await client.PostAsJsonAsync(
                $"{followUpBase}/api/followups/inactive",
                new { MemberId = item.MemberId, TrainerId = SaraTrainerId, InactiveDays = item.InactiveDays });

            if (createResp.IsSuccessStatusCode)
            {
                var created = await createResp.Content.ReadFromJsonAsync<FollowUpCaseApiDto>();
                if (created is not null)
                {
                    await client.PostAsJsonAsync(
                        $"{followUpBase}/api/followups/{created.Id}/nudge",
                        new { Message = item.NudgeMessage });
                }
            }
        }
        catch
        {
            // Fortsætter med live UI-state hvis FollowUpService ikke kører lokalt endnu
        }

        if (memberId == TheisMemberId)
        {
            ActiveMemberScreen = "restart";
        }

        NotifyStateChanged();
    }

    public void AcceptRestartWeek()
    {
        TheisPlanState = MemberPlanState.RestartAccepted;
        if (TheisCase.Status != "Genstartet")
        {
            TheisCase.Status = "Genstartet";
            ReturnedAfterNudgeCount = 2;
        }
        NotifyStateChanged();
    }

    public void PauseTheisPlan()
    {
        TheisPlanState = MemberPlanState.Paused;
        TheisCase.Status = "På pause";
        NotifyStateChanged();
    }

    public void ResetDemoFlow()
    {
        TheisPlanState = MemberPlanState.Active;
        TheisCase.Status = "Ny";
        TheisCase.NudgeMessage = null;
        ReturnedAfterNudgeCount = 1;
        ActiveMemberScreen = "home";
        NotifyStateChanged();
    }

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
