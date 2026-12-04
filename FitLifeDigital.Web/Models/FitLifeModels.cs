namespace FitLifeDigital.Web.Models;

public enum DemoViewMode
{
    SplitScreen,
    TrainerPortal,
    MemberApp,
    Login
}

public enum MemberPlanState
{
    Active,
    RestartAccepted,
    Paused
}

// --- DTOs til microservices ---
public record LoginRequestDto(string Username, string Password);
public record LoginResponseDto(string Token, string Role, DateTime ExpiresAtUtc);

public record MemberApiDto(Guid Id, string Name, Guid TrainerId, bool HasConsent);
public record ConsentApiRequest(bool ShareActivity);
public record MembershipStatusApiDto(bool HasPaid, bool HasActiveAccess, bool IsActive);

public record FollowUpCaseApiDto(
    Guid Id,
    Guid MemberId,
    Guid TrainerId,
    int InactiveDays,
    string Status,
    string? NudgeMessage);

// --- ViewModels til Trænerportal & Medlemsapp ---
public class InactiveCaseItem
{
    public Guid CaseId { get; init; } = Guid.NewGuid();
    public Guid MemberId { get; init; }
    public string Initials { get; init; } = "";
    public string FullName { get; init; } = "";
    public string MemberSince { get; init; } = "";
    public int InactiveDays { get; set; }
    public string ReasonSummary { get; set; } = "";
    public string LastWorkoutText { get; init; } = "";
    public bool HasConsent { get; set; }
    public bool IsActiveMembership { get; set; } = true;
    public string Status { get; set; } = "Ny"; // "Ny", "Skub sendt", "Genstartet", "På pause"
    public string? NudgeMessage { get; set; }
    public int[] WeeklyWorkouts { get; init; } = [];
}

public record DailySessionItem(string Time, string MemberName, string WorkoutType, string BadgeText, bool IsLiveNow = false);

public record RestartWorkoutItem(string DayCode, string Title, string Subtitle);
