using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "http://0.0.0.0:5080");
var connectionString = builder.Configuration.GetConnectionString("Ketel")
    ?? "Server=localhost,14331;Database=KetelCode;User Id=sa;Password=KetelLocal_2026!Secure;TrustServerCertificate=True;Encrypt=False";
builder.Services.AddDbContextFactory<KetelDbContext>(options => options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure(8)));
var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

var store = new PrototypeStore();
var dbFactory = app.Services.GetRequiredService<IDbContextFactory<KetelDbContext>>();
var persistGate = new SemaphoreSlim(1, 1);
var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var dbReady = false;
for (var attempt = 1; attempt <= 30 && !dbReady; attempt++)
{
    try
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        var existing = await db.AppState.FindAsync(1);
        if (existing is not null)
        {
            var snapshot = JsonSerializer.Deserialize<PrototypeSnapshot>(existing.Json, jsonOptions);
            if (snapshot is not null) store.Restore(snapshot);
        }
        dbReady = true;
    }
    catch when (attempt < 30) { await Task.Delay(TimeSpan.FromSeconds(2)); }
}
if (!dbReady) throw new InvalidOperationException("SQL Server در دسترس نیست. ابتدا دستور docker compose up -d ketel-sql را اجرا کنید.");

async Task PersistAsync()
{
    await persistGate.WaitAsync();
    try
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var json = JsonSerializer.Serialize(store.Snapshot(), jsonOptions);
        var row = await db.AppState.FindAsync(1);
        if (row is null) db.AppState.Add(new AppStateRecord { Json = json, UpdatedAt = DateTime.UtcNow });
        else { row.Json = json; row.UpdatedAt = DateTime.UtcNow; }
        await db.SaveChangesAsync();
    }
    finally { persistGate.Release(); }
}
store.OnChanged = () => _ = PersistAsync();
await PersistAsync();

var runner = new DockerJudgeRunner(
    Environment.GetEnvironmentVariable("KETEL_SANDBOX_IMAGE") ?? "ketelcode-sandbox:latest");
var jwtSecret = builder.Configuration["Jwt:SigningKey"] ?? Environment.GetEnvironmentVariable("JWT_SIGNING_KEY") ?? "Ketel-Local-Development-Key-Change-Before-Deployment-2026";
var tokens = new LocalTokenService(jwtSecret);

AppUser? User(HttpContext context)
{
    var header = context.Request.Headers.Authorization.FirstOrDefault();
    if (header is null || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
    var id = tokens.Validate(header[7..]);
    return id is null ? null : store.FindUser(id);
}
bool CanTeach(AppUser user) => user.Role == "Instructor" || user.Role == "TA";
IResult Forbidden() => Results.Json(new { error = "برای انجام این کار مجوز ندارید." }, statusCode: StatusCodes.Status403Forbidden);
IResult Unauthenticated() => Results.Json(new { error = "برای ادامه وارد حساب کاربری شوید." }, statusCode: StatusCodes.Status401Unauthorized);

app.MapPost("/api/auth/login", (LoginRequest request) =>
{
    var account = store.Users.FirstOrDefault(x => x.IsActive && x.Email.Equals(request.Email.Trim(), StringComparison.OrdinalIgnoreCase));
    if (account is null || !PasswordCrypto.Verify(request.Password, account.PasswordHash))
        return Results.Json(new { error = "ایمیل یا رمز عبور اشتباه است." }, statusCode: StatusCodes.Status401Unauthorized);
    return Results.Ok(new LoginResponse(tokens.Create(account.Id), new { account.Id, account.Name, account.Email, account.Role }));
});

app.MapGet("/api/session", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : Results.Ok(new { user, permissions = PermissionCatalog.For(user.Role) });
});
app.MapGet("/api/dashboard", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : Results.Ok(store.Dashboard(user));
});
app.MapGet("/api/users", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : user.Role != "Admin" ? Forbidden() : Results.Ok(store.Users);
});
app.MapGet("/api/roles", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : user.Role != "Admin" ? Forbidden() : Results.Ok(PermissionCatalog.All(store.Users));
});
app.MapPatch("/api/users/{id}/role", (string id, RoleUpdate request, HttpContext context) =>
{
    var actor = User(context);
    if (actor is null) return Unauthenticated();
    if (actor.Role != "Admin") return Forbidden();
    if (request.Role is not ("Admin" or "Instructor" or "TA" or "Student")) return Results.BadRequest(new { error = "نقش انتخاب‌شده معتبر نیست." });
    var result = store.ChangeRole(id, request.Role, actor);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.Ok(result.User);
});
app.MapPost("/api/users", (UserCreateRequest request, HttpContext context) =>
{
    var actor = User(context);
    if (actor is null) return Unauthenticated();
    if (actor.Role != "Admin") return Forbidden();
    if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email) || request.Password.Length < 10 || request.Role is not ("Admin" or "Instructor" or "TA" or "Student"))
        return Results.BadRequest(new { error = "نام، ایمیل، رمز عبور حداقل ۱۰ کاراکتری و نقش معتبر لازم است." });
    var result = store.AddUser(request, actor);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.Created("/api/users", result.User);
});
app.MapPatch("/api/users/{id}/active", (string id, UserActiveUpdate request, HttpContext context) =>
{
    var actor = User(context);
    if (actor is null) return Unauthenticated();
    if (actor.Role != "Admin") return Forbidden();
    var result = store.SetUserActive(id, request.IsActive, actor);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.Ok(result.User);
});
app.MapGet("/api/audit", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : user.Role != "Admin" ? Forbidden() : Results.Ok(store.AuditLogs.OrderByDescending(x => x.At));
});
app.MapGet("/api/courses", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : Results.Ok(store.CoursesFor(user));
});
app.MapGet("/api/teaching-assistants", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Instructor") return Forbidden();
    return Results.Ok(store.Users.Where(x => x.IsActive && x.Role == "TA").Select(x => new { x.Id, x.Name, x.Email }));
});
app.MapGet("/api/courses/{id:int}/roster", (int id, HttpContext context) =>
{
    var instructor = User(context);
    if (instructor is null) return Unauthenticated();
    if (instructor.Role != "Instructor" || !store.Courses.Any(x => x.Id == id && x.InstructorId == instructor.Id)) return Forbidden();
    return Results.Ok(store.CourseRoster(id));
});
app.MapGet("/api/courses/{id:int}/details", (int id, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    var details = store.CourseDetails(id, user);
    return details is null ? Forbidden() : Results.Ok(details);
});
app.MapGet("/api/courses/{id:int}/grades.csv", (int id, HttpContext context) =>
{
    var instructor = User(context);
    if (instructor is null) return Unauthenticated();
    if (instructor.Role != "Instructor" || !store.Courses.Any(x => x.Id == id && x.InstructorId == instructor.Id)) return Forbidden();
    var csv = store.GradeSheetCsv(id);
    return Results.File(System.Text.Encoding.UTF8.GetBytes("\uFEFF" + csv), "text/csv; charset=utf-8", $"ketel-course-{id}-grades.csv");
});
app.MapPost("/api/courses", (CourseRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Instructor") return Forbidden();
    if (string.IsNullOrWhiteSpace(request.Name)) return Results.BadRequest(new { error = "نام کلاس الزامی است." });
    var course = store.AddCourse(request.Name, user);
    return Results.Created("/api/courses", course);
});
app.MapPost("/api/courses/join", (JoinCourseRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Student") return Forbidden();
    var course = store.JoinCourse(request.Code, user);
    return course is null ? Results.NotFound(new { error = "کد عضویت معتبر نیست." }) : Results.Ok(course);
});
app.MapPost("/api/courses/{id:int}/tas", (int id, AssignTaRequest request, HttpContext context) =>
{
    var instructor = User(context);
    if (instructor is null) return Unauthenticated();
    if (instructor.Role != "Instructor") return Forbidden();
    var result = store.AssignTa(id, request.UserId, instructor);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.Ok(result.Course);
});
app.MapDelete("/api/courses/{id:int}/members/{memberId}", (int id, string memberId, HttpContext context) =>
{
    var instructor = User(context);
    if (instructor is null) return Unauthenticated();
    if (instructor.Role != "Instructor") return Forbidden();
    var result = store.RemoveCourseMember(id, memberId, instructor);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.NoContent();
});
app.MapGet("/api/problems", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    return Results.Ok(store.ProblemsFor(user));
});
app.MapPost("/api/problems", (ProblemRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (!CanTeach(user)) return Forbidden();
    if (!ValidProblem(request, out var error)) return Results.BadRequest(new { error });
    var problem = store.AddProblem(request, user);
    return Results.Created("/api/problems", problem);
});
app.MapPut("/api/problems/{id:int}", (int id, ProblemRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (!CanTeach(user)) return Forbidden();
    if (!ValidProblem(request, out var error)) return Results.BadRequest(new { error });
    var problem = store.UpdateProblem(id, request, user);
    return problem is null ? Results.NotFound(new { error = "مسئله پیدا نشد یا مجوز ویرایش آن را ندارید." }) : Results.Ok(problem);
});
bool ValidProblem(ProblemRequest request, out string error)
{
    if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Description) || request.Tests is null || request.Tests.Length == 0)
    { error = "عنوان، صورت مسئله و حداقل یک تست‌کیس لازم است."; return false; }
    if (request.Difficulty is not ("آسان" or "متوسط" or "سخت") || request.TimeLimitMs is < 100 or > 10000 || request.MemoryLimitMb is < 16 or > 1024)
    { error = "سطح دشواری یا محدودیت زمان/حافظه معتبر نیست."; return false; }
    if (request.AllowedLanguages is null || request.AllowedLanguages.Length == 0 || request.AllowedLanguages.Any(x => x is not ("Python" or "C++")))
    { error = "حداقل یک زبان مجاز معتبر انتخاب کنید."; return false; }
    error = ""; return true;
}
app.MapGet("/api/assignments", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    return Results.Ok(store.AssignmentsFor(user));
});
app.MapPost("/api/assignments", (AssignmentRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Instructor") return Forbidden();
    if (!store.Courses.Any(x => x.Id == request.CourseId && x.InstructorId == user.Id)) return Forbidden();
    if (string.IsNullOrWhiteSpace(request.Title) || request.ProblemIds is null) return Results.BadRequest(new { error = "عنوان و مسئله‌های تکلیف را وارد کنید." });
    var result = store.AddAssignment(request, user);
    return result.Error is not null ? Results.BadRequest(new { error = result.Error }) : Results.Created("/api/assignments", result.Assignment);
});
app.MapGet("/api/submissions", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role == "Admin") return Forbidden();
    var allowed = user.Role == "Student"
        ? store.Submissions.Values.Where(x => x.StudentId == user.Id)
        : store.Submissions.Values.Where(x => store.CanAccessCourse(user, x.CourseId));
    return Results.Ok(allowed.OrderByDescending(x => x.SubmittedAt).Select(SubmissionDto.From));
});
app.MapGet("/api/leaderboard", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role == "Admin") return Forbidden();
    var scope = context.Request.Query["scope"].ToString();
    int? courseId = int.TryParse(context.Request.Query["courseId"], out var parsedCourse) ? parsedCourse : null;
    int? assignmentId = int.TryParse(context.Request.Query["assignmentId"], out var parsedAssignment) ? parsedAssignment : null;
    if (scope == "global") return Results.Ok(store.Leaderboard(user, global: true));
    if (assignmentId is int aid)
    {
        var assignment = store.Assignments.FirstOrDefault(x => x.Id == aid && x.IsPublished);
        if (assignment is null) return Results.BadRequest(new { error = "تکلیف انتخاب‌شده پیدا نشد." });
        courseId ??= assignment.CourseId;
        if (courseId != assignment.CourseId) return Results.BadRequest(new { error = "تکلیف با کلاس انتخاب‌شده سازگار نیست." });
    }
    if (courseId is int cid && !store.CoursesFor(user).Any(x => x.Id == cid)) return Forbidden();
    return Results.Ok(store.Leaderboard(user, courseId, assignmentId));
});
app.MapPost("/api/submissions", (SubmissionRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Student") return Forbidden();
    if (string.IsNullOrWhiteSpace(request.Code) || request.Code.Length > 64_000)
        return Results.BadRequest(new { error = "کد باید بین ۱ تا ۶۴٬۰۰۰ نویسه باشد." });
    var problem = store.Problems.FirstOrDefault(x => x.Id == request.ProblemId);
    if (problem is null) return Results.NotFound(new { error = "مسئله پیدا نشد." });
    if (request.AssignmentId is int assignmentId)
    {
        var assignment = store.Assignments.FirstOrDefault(x => x.Id == assignmentId && x.IsPublished);
        if (assignment is null || !assignment.ProblemIds.Contains(problem.Id) || !store.Courses.Any(x => x.Id == assignment.CourseId && x.StudentIds.Contains(user.Id))) return Forbidden();
        var now = DateTimeOffset.UtcNow;
        if (now < assignment.StartsAt || now > assignment.DueAt) return Results.BadRequest(new { error = "ارسال خارج از بازهٔ زمانی تکلیف است." });
        if (store.Submissions.Values.Count(x => x.StudentId == user.Id && x.AssignmentId == assignmentId) >= assignment.MaxSubmissions)
            return Results.BadRequest(new { error = "سقف ارسال این تکلیف تکمیل شده است." });
    }
    else if (!problem.IsPublic) return Forbidden();
    if (!problem.AllowedLanguages.Contains(request.Language)) return Results.BadRequest(new { error = "این زبان برای مسئله مجاز نیست." });
    if (request.Language is not ("Python" or "C++"))
        return Results.BadRequest(new { error = "زبان انتخاب‌شده پشتیبانی نمی‌شود." });
    var submission = store.AddSubmission(request, user);
    _ = Task.Run(async () =>
    {
        try
        {
            store.SetJudging(submission.Id);
            var result = await runner.JudgeAsync(request.Language, request.Code, problem.Tests, problem.TimeLimitMs, problem.MemoryLimitMb);
            store.Complete(submission.Id, result);
        }
        catch (Exception ex)
        {
            store.Fail(submission.Id, ex.Message);
        }
    });
    return Results.Accepted($"/api/submissions", SubmissionDto.From(submission));
});
app.MapPost("/api/reviews", (ReviewRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (!CanTeach(user)) return Forbidden();
    if (string.IsNullOrWhiteSpace(request.Comment)) return Results.BadRequest(new { error = "متن بازبینی الزامی است." });
    var submission = store.Submissions.GetValueOrDefault(request.SubmissionId);
    if (submission is null) return Results.NotFound(new { error = "ارسال پیدا نشد." });
    if (!store.CanAccessCourse(user, submission.CourseId)) return Forbidden();
    return Results.Created("/api/reviews", store.AddReview(request, user));
});
app.MapPost("/api/similarity", (SimilarityRequest request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (!CanTeach(user)) return Forbidden();
    if (request.Threshold is < 0 or > 100) return Results.BadRequest(new { error = "آستانه باید بین صفر تا صد باشد." });
    if (request.CourseId is not int courseId || !store.CanAccessCourse(user, courseId)) return Forbidden();
    if (request.AssignmentId is int assignmentId && !store.Assignments.Any(x => x.Id == assignmentId && x.CourseId == courseId)) return Results.BadRequest(new { error = "تکلیف انتخاب‌شده با کلاس سازگار نیست." });
    store.LogSimilarityReport(user, courseId, request.AssignmentId, request.Threshold);
    return Results.Ok(store.FindSimilarities(courseId, request.Threshold, request.AssignmentId));
});
app.MapGet("/api/requests", (HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role == "Admin") return Forbidden();
    return Results.Ok(store.RequestsFor(user));
});
app.MapGet("/api/notifications", (HttpContext context) =>
{
    var user = User(context);
    return user is null ? Unauthenticated() : Results.Ok(store.NotificationsFor(user));
});
app.MapPatch("/api/notifications/{id:int}/read", (int id, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    return store.MarkNotificationRead(id, user) ? Results.NoContent() : Results.NotFound(new { error = "اعلان پیدا نشد." });
});
app.MapPost("/api/requests", (AcademicRequestCreate request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (user.Role != "Student") return Forbidden();
    if (!store.Courses.Any(x => x.StudentIds.Contains(user.Id) && !x.IsArchived)) return Results.BadRequest(new { error = "ابتدا با کد عضویت وارد یک کلاس شوید." });
    if (request.Kind is not ("Clarification" or "Regrade")) return Results.BadRequest(new { error = "نوع درخواست معتبر نیست." });
    if (string.IsNullOrWhiteSpace(request.Text)) return Results.BadRequest(new { error = "متن درخواست الزامی است." });
    if (request.Kind == "Regrade" && (request.SubmissionId is not int id || !store.Submissions.TryGetValue(id, out var s) || s.StudentId != user.Id || s.Status is "Pending" or "Judging"))
        return Results.BadRequest(new { error = "برای اعتراض باید ارسالِ داوری‌شدهٔ خودتان را انتخاب کنید." });
    return Results.Created("/api/requests", store.AddAcademicRequest(request, user));
});
app.MapPatch("/api/requests/{id:int}", (int id, AcademicRequestDecision request, HttpContext context) =>
{
    var user = User(context);
    if (user is null) return Unauthenticated();
    if (!CanTeach(user)) return Forbidden();
    if (request.Status is not ("Answered" or "Approved" or "Rejected") || string.IsNullOrWhiteSpace(request.Response) || request.CorrectedScore is < 0 or > 100)
        return Results.BadRequest(new { error = "وضعیت و پاسخ معتبر الزامی است." });
    var targetRequest = store.AcademicRequests.FirstOrDefault(x => x.Id == id);
    if (targetRequest?.Kind == "Regrade" && request.Status == "Approved" && request.CorrectedScore is null)
        return Results.BadRequest(new { error = "برای تأیید اعتراض، نمرهٔ اصلاح‌شده بین صفر تا صد وارد کنید." });
    var updated = store.DecideRequest(id, request, user);
    return updated is null ? Forbidden() : Results.Ok(updated);
});

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", sandbox = runner.Image }));
app.MapFallbackToFile("index.html");
app.Run();

record SubmissionRequest(int ProblemId, string Language, string Code, int? AssignmentId = null);
record RoleUpdate(string Role);
record UserCreateRequest(string Name, string Email, string Password, string Role);
record UserActiveUpdate(bool IsActive);
record CourseRequest(string Name);
record JoinCourseRequest(string Code);
record AssignTaRequest(string UserId);
record ProblemRequest(string Title, string Difficulty, string Description, string Input, string Output, TestCase[] Tests, string[]? Tags = null, string[]? AllowedLanguages = null, bool IsPublic = true, int TimeLimitMs = 2000, int MemoryLimitMb = 256);
record AssignmentRequest(int CourseId, string Title, DateTimeOffset StartsAt, DateTimeOffset DueAt, int[] ProblemIds, int LatePenaltyPercent = 0, int MaxSubmissions = 20, string Description = "");
record ReviewRequest(int SubmissionId, string Comment);
record SimilarityRequest(int? CourseId, int Threshold = 75, int? AssignmentId = null);
record AcademicRequestCreate(string Kind, string Text, int? SubmissionId, int? ProblemId);
record AcademicRequestDecision(string Status, string Response, int? CorrectedScore = null);
record ChangeRoleResult(AppUser? User, string? Error);
record AddAssignmentResult(Assignment? Assignment, string? Error);
record SubmissionDto(int Id, string StudentName, int ProblemId, string ProblemTitle, string Language, string Status, int Passed, int Total, int Score, long RuntimeMs, string? Message, DateTime SubmittedAt, int CourseId, int? AssignmentId)
{
    public static SubmissionDto From(Submission s) => new(s.Id, s.StudentName, s.ProblemId, s.ProblemTitle, s.Language, s.Status, s.Passed, s.Total, s.Score, s.RuntimeMs, s.Message, s.SubmittedAt, s.CourseId, s.AssignmentId);
}
public sealed record TestCase(string Input, string Expected);
record JudgeResult(string Status, int Passed, int Total, long RuntimeMs, string? Message);

sealed class Problem(int id, string title, string difficulty, string description, string input, string output, TestCase[] tests)
{
    public int Id { get; } = id;
    public string Title { get; set; } = title;
    public string Difficulty { get; set; } = difficulty;
    public string Description { get; set; } = description;
    public string Input { get; set; } = input;
    public string Output { get; set; } = output;
    public int TestCount => Tests.Length;
    public string CreatedById { get; set; } = "instructor";
    public bool IsPublic { get; set; } = true;
    public string[] Tags { get; set; } = [];
    public string[] AllowedLanguages { get; set; } = ["Python", "C++"];
    public int TimeLimitMs { get; set; } = 2000;
    public int MemoryLimitMb { get; set; } = 256;
    [JsonIgnore] public TestCase[] Tests { get; private set; } = tests;
    public void ReplaceTests(TestCase[] tests) => Tests = tests;
}

sealed class Submission(int id, string studentId, string studentName, int courseId, int problemId, string problemTitle, string language, string code, int? assignmentId = null, DateTime? submittedAt = null)
{
    public int Id { get; } = id;
    public string StudentName { get; } = studentName;
    public string StudentId { get; } = studentId;
    public int CourseId { get; } = courseId;
    public int? AssignmentId { get; } = assignmentId;
    public int ProblemId { get; } = problemId;
    public string ProblemTitle { get; } = problemTitle;
    public string Language { get; } = language;
    public string Code { get; } = code;
    public string Status { get; set; } = "Pending";
    public int Passed { get; set; }
    public int Total { get; set; }
    public int Score { get; set; }
    public long RuntimeMs { get; set; }
    public string? Message { get; set; }
    public DateTime SubmittedAt { get; } = submittedAt ?? DateTime.UtcNow;
}

sealed class AppUser(string id, string name, string email, string role, string? passwordHash = null)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Email { get; } = email;
    public string Role { get; set; } = role;
    public bool IsActive { get; set; } = true;
    [JsonIgnore] public string PasswordHash { get; set; } = passwordHash ?? PasswordCrypto.Hash("KetelDemo#2026");
}
public sealed record Course(int Id, string Name, string Code, string InstructorId, string[] TeachingAssistantIds, string[] StudentIds, bool IsArchived = false);
public sealed record Assignment(int Id, int CourseId, string Title, DateTimeOffset StartsAt, DateTimeOffset DueAt, int LatePenaltyPercent, int[] ProblemIds, bool IsPublished, int MaxSubmissions = 20, string Description = "");
public sealed record CodeReview(int Id, int SubmissionId, string ReviewerName, string Comment, DateTime CreatedAt);
public sealed class NotificationItem(int id, string userId, string title, string message, DateTime createdAt = default)
{
    public int Id { get; } = id;
    public string UserId { get; } = userId;
    public string Title { get; } = title;
    public string Message { get; } = message;
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; } = createdAt == default ? DateTime.UtcNow : createdAt;
}
record SimilarityMatch(int FirstSubmissionId, string FirstStudent, int SecondSubmissionId, string SecondStudent, int Percent);
sealed class AcademicRequest(int id, string kind, string text, string requesterId, string requesterName, int? submissionId, int? problemId, int courseId, DateTime? createdAt = null)
{
    public int Id { get; } = id;
    public string Kind { get; } = kind;
    public string Text { get; } = text;
    public string RequesterId { get; } = requesterId;
    public string RequesterName { get; } = requesterName;
    public int? SubmissionId { get; } = submissionId;
    public int? ProblemId { get; } = problemId;
    public int CourseId { get; } = courseId;
    public string Status { get; set; } = "Submitted";
    public string? Response { get; set; }
    public string? ReviewerName { get; set; }
    public int? CorrectedScore { get; set; }
    public DateTime CreatedAt { get; } = createdAt ?? DateTime.UtcNow;
}
public sealed record AuditLog(int Id, string ActorName, string Action, string Details, DateTime At);

static class PermissionCatalog
{
    public static object[] All(IEnumerable<AppUser> users)
    {
        var descriptions = new Dictionary<string, string>
        {
            ["Admin"] = "مدیریت حساب‌ها، تخصیص نقش و مشاهدهٔ رویدادهای ممیزی سامانه.",
            ["Instructor"] = "مدیریت کلاس، تخصیص TA، تعریف و انتشار تکلیف، ارزیابی و رسیدگی آموزشی.",
            ["TA"] = "همکاری در کلاس تخصیص‌یافته؛ مدیریت مسئله، بازبینی کد و رسیدگی به درخواست‌ها.",
            ["Student"] = "عضویت در کلاس، مشاهدهٔ تکالیف، ارسال پاسخ و پیگیری نتیجه و درخواست‌ها."
        };
        return descriptions.Select(x => (object)new
        {
            role = x.Key,
            title = x.Key switch { "Admin" => "مدیر سیستم", "Instructor" => "استاد", "TA" => "دستیار آموزشی (TA)", _ => "دانشجو" },
            description = x.Value,
            activeUsers = users.Count(u => u.IsActive && u.Role == x.Key),
            permissions = For(x.Key)
        }).ToArray();
    }
    public static string[] For(string role) => role switch
    {
        "Admin" => ["مدیریت کاربران و نقش‌ها", "مشاهدهٔ سوابق ممیزی", "مشاهده و مدیریت کلاس‌ها"],
        "Instructor" => ["ایجاد کلاس و تکلیف", "تعریف مسئله و تست‌کیس", "مشاهدهٔ ارسال‌ها و رتبه‌بندی کلاس", "بازبینی کد و تحلیل شباهت", "رسیدگی به پرسش و اعتراض"],
        "TA" => ["مشاهدهٔ کلاس‌های تخصیص‌یافته", "تعریف مسئله و تست‌کیس", "بازبینی کد و تحلیل شباهت", "رسیدگی به درخواست‌های آموزشی"],
        _ => ["عضویت در کلاس", "مشاهدهٔ مسائل و تکالیف منتشرشده", "ارسال کد و مشاهدهٔ نتیجه", "مشاهدهٔ رتبه‌بندی", "ثبت پرسش و اعتراض نمره"]
    };
}

sealed class PrototypeStore
{
    private int nextId = 101;
    private int nextProblemId = 4;
    private int nextCourseId = 2;
    private int nextAssignmentId = 1;
    private int nextRequestId = 1;
    private int nextReviewId = 1;
    private readonly object gate = new();
    public Action? OnChanged { get; set; }
    public List<AppUser> Users { get; } =
    [
        new("admin", "آرمان مدیر", "admin@ketel.local", "Admin"),
        new("instructor", "دکتر رضایی", "instructor@ketel.local", "Instructor"),
        new("ta", "سارا دستیار", "ta@ketel.local", "TA"),
        new("student", "پارسا ایمانی", "student@ketel.local", "Student")
    ];
    public List<Course> Courses { get; } = [new(1, "مهندسی نرم‌افزار ۱", "KTL-1405", "instructor", ["ta"], ["student"] )];
    public List<Assignment> Assignments { get; } = [];
    public List<AcademicRequest> AcademicRequests { get; } = [];
    public List<CodeReview> CodeReviews { get; } = [];
    public List<NotificationItem> Notifications { get; } = [];
    private int nextNotificationId = 1;
    public List<AuditLog> AuditLogs { get; } = [];
    public List<Problem> Problems { get; } =
    [
        new(1, "جمع دو عدد", "آسان", "دو عدد صحیح a و b را دریافت کنید و مجموع آن‌ها را چاپ کنید.", "یک خط شامل دو عدد صحیح a و b", "مجموع a و b", [new("2 3\n", "5"), new("-7 10\n", "3"), new("100 250\n", "350")]),
        new(2, "بزرگ‌ترین عدد", "آسان", "سه عدد صحیح دریافت کنید و بزرگ‌ترین مقدار را چاپ کنید.", "یک خط شامل سه عدد صحیح", "بزرگ‌ترین عدد", [new("1 9 4\n", "9"), new("-5 -2 -8\n", "-2"), new("7 7 2\n", "7")]),
        new(3, "شمارش اعداد زوج", "متوسط", "n و سپس n عدد دریافت کنید و تعداد اعداد زوج را چاپ کنید.", "خط اول n و خط دوم n عدد", "تعداد اعداد زوج", [new("5\n1 2 4 7 8\n", "3"), new("3\n1 3 5\n", "0")])
    ];
    public ConcurrentDictionary<int, Submission> Submissions { get; } = new();

    public AppUser? FindUser(string id) => Users.FirstOrDefault(x => x.Id == id && x.IsActive);
    public bool CanAccessCourse(AppUser user, int courseId)
    {
        var course = Courses.FirstOrDefault(x => x.Id == courseId);
        return course is not null && (user.Role == "Instructor" && course.InstructorId == user.Id || user.Role == "TA" && course.TeachingAssistantIds.Contains(user.Id));
    }
    public IEnumerable<Course> CoursesFor(AppUser user) => user.Role switch
    {
        "Admin" => Courses,
        "Instructor" => Courses.Where(x => x.InstructorId == user.Id),
        "TA" => Courses.Where(x => x.TeachingAssistantIds.Contains(user.Id)),
        _ => Courses.Where(x => x.StudentIds.Contains(user.Id))
    };
    public IEnumerable<Assignment> AssignmentsFor(AppUser user) => Assignments.Where(x =>
        user.Role == "Admin" || user.Role == "Instructor" && Courses.Any(c => c.Id == x.CourseId && c.InstructorId == user.Id) ||
        user.Role == "TA" && CanAccessCourse(user, x.CourseId) || user.Role == "Student" && x.IsPublished && Courses.Any(c => c.Id == x.CourseId && c.StudentIds.Contains(user.Id)));
    public IEnumerable<Problem> ProblemsFor(AppUser user)
    {
        if (user.Role != "Student") return Problems;
        var assignedIds = AssignmentsFor(user).Where(x => x.IsPublished).SelectMany(x => x.ProblemIds).ToHashSet();
        return Problems.Where(x => x.IsPublic || assignedIds.Contains(x.Id));
    }
    public object CourseRoster(int courseId)
    {
        var course = Courses.First(x => x.Id == courseId);
        return new
        {
            teachingAssistants = Users.Where(x => course.TeachingAssistantIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.Email, x.IsActive }),
            students = Users.Where(x => course.StudentIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.Email, x.IsActive })
        };
    }
    public object? CourseDetails(int courseId, AppUser viewer)
    {
        var course = Courses.FirstOrDefault(x => x.Id == courseId && !x.IsArchived);
        if (course is null || !CoursesFor(viewer).Any(x => x.Id == courseId)) return null;
        var assignments = Assignments.Where(x => x.CourseId == courseId && (viewer.Role != "Student" || x.IsPublished)).ToArray();
        var memberDtos = Users.Where(x => course.TeachingAssistantIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.Email, Role = "TA" })
            .Concat(Users.Where(x => course.StudentIds.Contains(x.Id)).Select(x => new { x.Id, x.Name, x.Email, Role = "Student" })).ToArray();
        return new
        {
            course,
            instructor = Users.Where(x => x.Id == course.InstructorId).Select(x => new { x.Id, x.Name, x.Email, Role = "Instructor" }).FirstOrDefault(),
            members = memberDtos,
            assignments = assignments.Select(a => new
            {
                assignment = a,
                problems = Problems.Where(p => a.ProblemIds.Contains(p.Id)).Select(p => new { p.Id, p.Title, p.Difficulty, p.Description, p.Tags, p.TestCount })
            })
        };
    }
    public string GradeSheetCsv(int courseId)
    {
        static string Cell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var course = Courses.First(x => x.Id == courseId);
        var lines = new List<string> { "StudentId,Name,Email,Submissions,Accepted,AverageScore" };
        foreach (var student in Users.Where(x => course.StudentIds.Contains(x.Id)).OrderBy(x => x.Name))
        {
            var rows = Submissions.Values.Where(x => x.CourseId == courseId && x.StudentId == student.Id && x.Status is not ("Pending" or "Judging")).ToArray();
            var average = rows.Length == 0 ? 0 : (int)Math.Round(rows.Average(x => x.Score));
            lines.Add(string.Join(',', Cell(student.Id), Cell(student.Name), Cell(student.Email), rows.Length, rows.Count(x => x.Status == "Accepted"), average));
        }
        return string.Join("\r\n", lines);
    }

    public object Dashboard(AppUser user)
    {
        var courses = CoursesFor(user).ToArray();
        var submissions = user.Role switch
        {
            "Student" => Submissions.Values.Where(x => x.StudentId == user.Id).ToArray(),
            "Admin" => [],
            _ => Submissions.Values.Where(x => courses.Any(c => c.Id == x.CourseId)).ToArray()
        };
        return new { user = new { user.Id, user.Name, user.Role }, courses = courses.Length, students = courses.Sum(x => x.StudentIds.Length), assignments = AssignmentsFor(user).Count(), problems = Problems.Count, submissions = submissions.Length, accepted = submissions.Count(x => x.Status == "Accepted") };
    }

    public object AddCourse(string name, AppUser instructor)
    {
        lock (gate)
        {
            var code = $"KTL-{Random.Shared.Next(1000, 9999)}";
            var course = new Course(nextCourseId++, name.Trim(), code, instructor.Id, [], []);
            Courses.Add(course); Audit(instructor, "CourseCreated", $"ایجاد کلاس {course.Name}"); return course;
        }
    }
    public Course? JoinCourse(string code, AppUser student)
    {
        lock (gate)
        {
            var index = Courses.FindIndex(x => x.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase) && !x.IsArchived);
            if (index < 0) return null;
            var course = Courses[index];
            if (!course.StudentIds.Contains(student.Id)) Courses[index] = course with { StudentIds = [.. course.StudentIds, student.Id] };
            Audit(student, "CourseJoined", $"عضویت در کلاس {course.Name}"); return Courses[index];
        }
    }
    public (Course? Course, string? Error) AssignTa(int courseId, string taId, AppUser instructor)
    {
        lock (gate)
        {
            var index = Courses.FindIndex(x => x.Id == courseId && x.InstructorId == instructor.Id);
            if (index < 0) return (null, "کلاس متعلق به این استاد نیست.");
            var ta = FindUser(taId);
            if (ta is null || ta.Role != "TA") return (null, "کاربر فعال با نقش دستیار آموزشی پیدا نشد.");
            var course = Courses[index];
            if (!course.TeachingAssistantIds.Contains(ta.Id)) Courses[index] = course with { TeachingAssistantIds = [.. course.TeachingAssistantIds, ta.Id] };
            Audit(instructor, "TeachingAssistantAssigned", $"تخصیص {ta.Name} به کلاس {course.Name}");
            return (Courses[index], null);
        }
    }
    public (Course? Course, string? Error) RemoveCourseMember(int courseId, string memberId, AppUser instructor)
    {
        lock (gate)
        {
            var index = Courses.FindIndex(x => x.Id == courseId && x.InstructorId == instructor.Id);
            if (index < 0) return (null, "کلاس متعلق به این استاد نیست.");
            var course = Courses[index];
            var target = Users.FirstOrDefault(x => x.Id == memberId);
            if (target is null) return (null, "عضو پیدا نشد.");
            if (course.StudentIds.Contains(memberId)) Courses[index] = course with { StudentIds = course.StudentIds.Where(x => x != memberId).ToArray() };
            else if (course.TeachingAssistantIds.Contains(memberId)) Courses[index] = course with { TeachingAssistantIds = course.TeachingAssistantIds.Where(x => x != memberId).ToArray() };
            else return (null, "این کاربر عضو این کلاس نیست.");
            Audit(instructor, "CourseMemberRemoved", $"حذف {target.Name} از کلاس {course.Name}");
            return (Courses[index], null);
        }
    }
    public Problem AddProblem(ProblemRequest request, AppUser author)
    {
        lock (gate)
        {
            var problem = new Problem(nextProblemId++, request.Title.Trim(), request.Difficulty, request.Description.Trim(), request.Input, request.Output, request.Tests)
            {
                CreatedById = author.Id, IsPublic = request.IsPublic, Tags = (request.Tags ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                AllowedLanguages = request.AllowedLanguages ?? ["Python", "C++"], TimeLimitMs = request.TimeLimitMs, MemoryLimitMb = request.MemoryLimitMb
            };
            Problems.Add(problem); Audit(author, "ProblemCreated", $"تعریف مسئله {problem.Title}"); return problem;
        }
    }
    public Problem? UpdateProblem(int id, ProblemRequest request, AppUser author)
    {
        lock (gate)
        {
            var problem = Problems.FirstOrDefault(x => x.Id == id);
            if (problem is null || problem.CreatedById != author.Id && !(author.Role == "Instructor" && Assignments.Any(a => a.ProblemIds.Contains(id) && Courses.Any(c => c.Id == a.CourseId && c.InstructorId == author.Id)))) return null;
            problem.Title = request.Title.Trim(); problem.Difficulty = request.Difficulty; problem.Description = request.Description.Trim();
            problem.Input = request.Input; problem.Output = request.Output; problem.ReplaceTests(request.Tests);
            problem.IsPublic = request.IsPublic; problem.Tags = (request.Tags ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            problem.AllowedLanguages = request.AllowedLanguages ?? ["Python", "C++"]; problem.TimeLimitMs = request.TimeLimitMs; problem.MemoryLimitMb = request.MemoryLimitMb;
            Audit(author, "ProblemUpdated", $"ویرایش مسئله {problem.Title}"); return problem;
        }
    }
    public AddAssignmentResult AddAssignment(AssignmentRequest request, AppUser instructor)
    {
        if (request.DueAt <= request.StartsAt) return new(null, "مهلت پایان باید بعد از زمان شروع باشد.");
        if (request.LatePenaltyPercent is < 0 or > 100) return new(null, "درصد جریمه باید بین صفر تا صد باشد.");
        if (request.MaxSubmissions is < 1 or > 100) return new(null, "سقف ارسال باید بین ۱ تا ۱۰۰ باشد.");
        if (request.ProblemIds.Length == 0 || request.ProblemIds.Any(id => Problems.All(p => p.Id != id))) return new(null, "حداقل یک مسئلهٔ معتبر انتخاب کنید.");
        lock (gate)
        {
            var assignment = new Assignment(nextAssignmentId++, request.CourseId, request.Title.Trim(), request.StartsAt, request.DueAt, request.LatePenaltyPercent, request.ProblemIds, true, request.MaxSubmissions, request.Description.Trim());
            Assignments.Add(assignment);
            foreach (var studentId in Courses.First(x => x.Id == request.CourseId).StudentIds) AddNotification(studentId, "تکلیف جدید", $"تکلیف «{assignment.Title}» منتشر شد.");
            Audit(instructor, "AssignmentPublished", $"انتشار تکلیف {assignment.Title}"); return new(assignment, null);
        }
    }
    public Submission AddSubmission(SubmissionRequest r, AppUser student)
    {
        lock (gate)
        {
            var p = Problems.First(x => x.Id == r.ProblemId);
            var course = r.AssignmentId is int assignmentId ? Courses.First(x => x.Id == Assignments.First(a => a.Id == assignmentId).CourseId) : null;
            var s = new Submission(nextId++, student.Id, student.Name, course?.Id ?? 0, p.Id, p.Title, r.Language, r.Code, r.AssignmentId);
            Submissions[s.Id] = s;
            Audit(student, "SubmissionCreated", $"ارسال پاسخ برای {p.Title}");
            return s;
        }
    }
    public object AddReview(ReviewRequest request, AppUser reviewer)
    {
        lock (gate)
        {
            var review = new CodeReview(nextReviewId++, request.SubmissionId, reviewer.Name, request.Comment.Trim(), DateTime.UtcNow);
            CodeReviews.Add(review); AddNotification(Submissions[request.SubmissionId].StudentId, "بازبینی دستی ثبت شد", $"برای ارسال مسئلهٔ «{Submissions[request.SubmissionId].ProblemTitle}» بازخوردی ثبت شده است.");
            Audit(reviewer, "CodeReviewed", $"بازبینی ارسال {request.SubmissionId}"); return review;
        }
    }
    public void LogSimilarityReport(AppUser instructor, int courseId, int? assignmentId, int threshold) => Audit(instructor, "SimilarityReportGenerated", $"تحلیل شباهت کلاس {courseId}، تکلیف {assignmentId?.ToString() ?? "همه"}، آستانه {threshold}%");
    public SimilarityMatch[] FindSimilarities(int courseId, int threshold, int? assignmentId = null)
    {
        var items = Submissions.Values.Where(x => x.CourseId == courseId && (assignmentId is null || x.AssignmentId == assignmentId) && x.Status is "Accepted" or "WrongAnswer").ToArray();
        var matches = new List<SimilarityMatch>();
        for (var i = 0; i < items.Length; i++) for (var j = i + 1; j < items.Length; j++)
        {
            if (items[i].ProblemId != items[j].ProblemId) continue;
            var a = Tokens(items[i].Code); var b = Tokens(items[j].Code);
            var union = a.Union(b).Count(); var percent = union == 0 ? 100 : (int)Math.Round(100d * a.Intersect(b).Count() / union);
            if (percent >= threshold) matches.Add(new(items[i].Id, items[i].StudentName, items[j].Id, items[j].StudentName, percent));
        }
        return matches.ToArray();
    }
    private static HashSet<string> Tokens(string source) => source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 1).ToHashSet(StringComparer.Ordinal);
    public AcademicRequest AddAcademicRequest(AcademicRequestCreate request, AppUser student)
    {
        lock (gate)
        {
            var course = request.SubmissionId is int id && Submissions.TryGetValue(id, out var submission)
                ? submission.CourseId : Courses.FirstOrDefault(x => x.StudentIds.Contains(student.Id))?.Id ?? Courses[0].Id;
            var item = new AcademicRequest(nextRequestId++, request.Kind, request.Text.Trim(), student.Id, student.Name, request.SubmissionId, request.ProblemId, course);
            AcademicRequests.Add(item); Audit(student, request.Kind + "Created", $"ثبت درخواست {item.Id}"); return item;
        }
    }
    public IEnumerable<AcademicRequest> RequestsFor(AppUser user) => user.Role == "Student"
        ? AcademicRequests.Where(x => x.RequesterId == user.Id)
        : AcademicRequests.Where(x => CanAccessCourse(user, x.CourseId));
    public AcademicRequest? DecideRequest(int id, AcademicRequestDecision decision, AppUser reviewer)
    {
        lock (gate)
        {
            var item = AcademicRequests.FirstOrDefault(x => x.Id == id);
            if (item is null || !CanAccessCourse(reviewer, item.CourseId)) return null;
            if (item.Kind == "Regrade" && decision.Status == "Approved")
            {
                if (decision.CorrectedScore is not int corrected || corrected is < 0 or > 100 || item.SubmissionId is not int submissionId || !Submissions.TryGetValue(submissionId, out var submission)) return null;
                submission.Score = corrected;
            }
            else if (decision.CorrectedScore is not null) return null;
            item.Status = decision.Status; item.Response = decision.Response.Trim(); item.ReviewerName = reviewer.Name;
            item.CorrectedScore = decision.CorrectedScore;
            AddNotification(item.RequesterId, "درخواست آموزشی پاسخ داده شد", $"پاسخ درخواست شما ثبت شد: {decision.Status}");
            Audit(reviewer, "AcademicRequestDecided", $"رسیدگی به درخواست {id}: {decision.Status}"); return item;
        }
    }
    public ChangeRoleResult ChangeRole(string id, string role, AppUser actor)
    {
        lock (gate)
        {
            var target = Users.FirstOrDefault(x => x.Id == id && x.IsActive);
            if (target is null) return new(null, "کاربر پیدا نشد.");
            if (target.Role == "Admin" && role != "Admin" && Users.Count(x => x.Role == "Admin" && x.IsActive) == 1) return new(null, "نقش آخرین مدیر فعال قابل حذف نیست.");
            var old = target.Role; target.Role = role; Audit(actor, "UserRoleChanged", $"تغییر نقش {target.Name} از {old} به {role}"); return new(target, null);
        }
    }
    public ChangeRoleResult AddUser(UserCreateRequest request, AppUser actor)
    {
        lock (gate)
        {
            if (Users.Any(x => x.Email.Equals(request.Email.Trim(), StringComparison.OrdinalIgnoreCase))) return new(null, "این ایمیل قبلاً ثبت شده است.");
            var user = new AppUser("user-" + Guid.NewGuid().ToString("N")[..8], request.Name.Trim(), request.Email.Trim(), request.Role, PasswordCrypto.Hash(request.Password));
            Users.Add(user); Audit(actor, "UserCreated", $"ایجاد حساب {user.Name} با نقش {user.Role}"); return new(user, null);
        }
    }
    public ChangeRoleResult SetUserActive(string id, bool isActive, AppUser actor)
    {
        lock (gate)
        {
            var target = Users.FirstOrDefault(x => x.Id == id);
            if (target is null) return new(null, "کاربر پیدا نشد.");
            if (!isActive && target.Role == "Admin" && target.IsActive && Users.Count(x => x.Role == "Admin" && x.IsActive) == 1)
                return new(null, "آخرین مدیر فعال را نمی‌توان غیرفعال کرد.");
            target.IsActive = isActive; Audit(actor, isActive ? "UserActivated" : "UserDeactivated", $"تغییر وضعیت حساب {target.Name}"); return new(target, null);
        }
    }
    private void Audit(AppUser actor, string action, string details) { AuditLogs.Add(new(AuditLogs.Count + 1, actor.Name, action, details, DateTime.UtcNow)); OnChanged?.Invoke(); }
    private void AddNotification(string userId, string title, string message) => Notifications.Add(new(nextNotificationId++, userId, title, message));
    public NotificationItem[] NotificationsFor(AppUser user) => Notifications.Where(x => x.UserId == user.Id).OrderByDescending(x => x.CreatedAt).ToArray();
    public bool MarkNotificationRead(int id, AppUser user)
    {
        var notification = Notifications.FirstOrDefault(x => x.Id == id && x.UserId == user.Id);
        if (notification is null) return false;
        notification.IsRead = true; OnChanged?.Invoke(); return true;
    }
    public void SetJudging(int id) { if (Submissions.TryGetValue(id, out var s)) { s.Status = "Judging"; OnChanged?.Invoke(); } }
    public void Complete(int id, JudgeResult result)
    {
        if (!Submissions.TryGetValue(id, out var s)) return;
        s.Status = result.Status; s.Passed = result.Passed; s.Total = result.Total;
        s.Score = result.Total == 0 ? 0 : (int)Math.Round(100d * result.Passed / result.Total);
        s.RuntimeMs = result.RuntimeMs; s.Message = result.Message;
        AddNotification(s.StudentId, "نتیجهٔ داوری آماده است", $"ارسال مسئلهٔ «{s.ProblemTitle}» با وضعیت {s.Status} پایان یافت.");
        OnChanged?.Invoke();
    }
    public void Fail(int id, string message)
    {
        if (Submissions.TryGetValue(id, out var s)) { s.Status = "JudgeSystemError"; s.Message = message; OnChanged?.Invoke(); }
    }

    public PrototypeSnapshot Snapshot()
    {
        lock (gate) return new(
            Users.Select(x => new UserState(x.Id, x.Name, x.Email, x.Role, x.IsActive, x.PasswordHash)).ToArray(),
            Courses.ToArray(), Assignments.ToArray(),
            Problems.Select(x => new ProblemState(x.Id, x.Title, x.Difficulty, x.Description, x.Input, x.Output, x.Tests, x.CreatedById, x.IsPublic, x.Tags, x.AllowedLanguages, x.TimeLimitMs, x.MemoryLimitMb)).ToArray(),
            Submissions.Values.Select(x => new SubmissionState(x.Id, x.StudentId, x.StudentName, x.CourseId, x.ProblemId, x.ProblemTitle, x.Language, x.Code, x.AssignmentId, x.Status, x.Passed, x.Total, x.Score, x.RuntimeMs, x.Message, x.SubmittedAt)).ToArray(),
            AcademicRequests.Select(x => new AcademicState(x.Id, x.Kind, x.Text, x.RequesterId, x.RequesterName, x.SubmissionId, x.ProblemId, x.CourseId, x.Status, x.Response, x.ReviewerName, x.CreatedAt, x.CorrectedScore)).ToArray(),
            CodeReviews.ToArray(), Notifications.ToArray(), AuditLogs.ToArray(), nextId, nextProblemId, nextCourseId, nextAssignmentId, nextRequestId, nextReviewId);
    }
    public void Restore(PrototypeSnapshot snapshot)
    {
        lock (gate)
        {
            Users.Clear();
            Users.AddRange(snapshot.Users.Select(x => new AppUser(x.Id, x.Name, x.Email, x.Role, x.PasswordHash) { IsActive = x.IsActive }));
            Courses.Clear(); Courses.AddRange(snapshot.Courses);
            Assignments.Clear(); Assignments.AddRange(snapshot.Assignments);
            Problems.Clear(); Problems.AddRange(snapshot.Problems.Select(x => new Problem(x.Id, x.Title, x.Difficulty, x.Description, x.Input, x.Output, x.Tests ?? []) { CreatedById = x.CreatedById, IsPublic = x.IsPublic,
                Tags = x.Tags ?? [], AllowedLanguages = x.AllowedLanguages ?? ["Python", "C++"], TimeLimitMs = x.TimeLimitMs, MemoryLimitMb = x.MemoryLimitMb
            }));
            Submissions.Clear();
            foreach (var x in snapshot.Submissions)
            {
                var submission = new Submission(x.Id, x.StudentId, x.StudentName, x.CourseId, x.ProblemId, x.ProblemTitle, x.Language, x.Code, x.AssignmentId, x.SubmittedAt)
                { Status = x.Status, Passed = x.Passed, Total = x.Total, Score = x.Score, RuntimeMs = x.RuntimeMs, Message = x.Message };
                Submissions[submission.Id] = submission;
            }
            AcademicRequests.Clear();
            foreach (var x in snapshot.AcademicRequests)
            {
                var request = new AcademicRequest(x.Id, x.Kind, x.Text, x.RequesterId, x.RequesterName, x.SubmissionId, x.ProblemId, x.CourseId, x.CreatedAt)
                { Status = x.Status, Response = x.Response, ReviewerName = x.ReviewerName, CorrectedScore = x.CorrectedScore };
                AcademicRequests.Add(request);
            }
            CodeReviews.Clear(); CodeReviews.AddRange(snapshot.CodeReviews);
            Notifications.Clear(); Notifications.AddRange(snapshot.Notifications ?? []);
            nextNotificationId = Notifications.Count == 0 ? 1 : Notifications.Max(x => x.Id) + 1;
            AuditLogs.Clear(); AuditLogs.AddRange(snapshot.AuditLogs);
            nextId = snapshot.NextSubmissionId; nextProblemId = snapshot.NextProblemId; nextCourseId = snapshot.NextCourseId;
            nextAssignmentId = snapshot.NextAssignmentId; nextRequestId = snapshot.NextRequestId; nextReviewId = snapshot.NextReviewId;
        }
    }
    public object[] Leaderboard(AppUser user, int? courseId = null, int? assignmentId = null, bool global = false)
    {
        var rows = Submissions.Values.Where(x => x.Status is "Accepted" or "WrongAnswer");
        if (global) rows = rows.Where(x => x.AssignmentId is null && x.CourseId == 0);
        else if (assignmentId is int aid) rows = rows.Where(x => x.AssignmentId == aid);
        else if (courseId is int cid) rows = rows.Where(x => x.CourseId == cid);
        else
        {
            var courseIds = CoursesFor(user).Select(x => x.Id).ToHashSet();
            rows = rows.Where(x => courseIds.Contains(x.CourseId));
        }
        var scores = rows.GroupBy(x => x.StudentId).ToDictionary(g => g.Key, g => (Score: g.Sum(x => x.Score), Solved: g.Count(x => x.Status == "Accepted"), Submissions: g.Count()));
        var studentIds = global ? scores.Keys.ToArray() : courseId is int selectedCourse ? Courses.First(x => x.Id == selectedCourse).StudentIds : assignmentId is int selectedAssignment ? Courses.First(x => x.Id == Assignments.First(a => a.Id == selectedAssignment).CourseId).StudentIds : CoursesFor(user).SelectMany(x => x.StudentIds).Distinct().ToArray();
        var result = Users.Where(x => studentIds.Contains(x.Id)).Select(x =>
        {
            var score = scores.GetValueOrDefault(x.Id);
            return new { name = x.Name, score = score.Score, solved = score.Solved, submissions = score.Submissions };
        }).OrderByDescending(x => x.score).ThenByDescending(x => x.solved).Cast<object>().ToArray();
        return result;
    }
}

sealed class DockerJudgeRunner(string image)
{
    public string Image { get; } = image;

    public async Task<JudgeResult> JudgeAsync(string language, string code, TestCase[] tests, int timeLimitMs = 2000, int memoryLimitMb = 256)
    {
        var started = Stopwatch.StartNew();
        var dir = Path.Combine(Path.GetTempPath(), "ketel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var ext = language == "Python" ? "py" : "cpp";
            var source = Path.Combine(dir, "main." + ext);
            await File.WriteAllTextAsync(source, code);
            var passed = 0;
            string? message = null;
            foreach (var test in tests)
            {
                var command = language == "Python" ? "python3 /input/main.py" : "g++ -std=c++17 -O2 /input/main.cpp -o /tmp/main && /tmp/main";
                var result = await RunContainerAsync(dir, command, test.Input, timeLimitMs, memoryLimitMb);
                if (result.ExitCode != 0)
                {
                    message = CleanOutput(result.Error);
                    var status = result.TimedOut ? "TimeLimitExceeded" : language == "C++" && result.Error.Contains("error:") ? "CompilationError" : "RuntimeError";
                    return new(status, passed, tests.Length, started.ElapsedMilliseconds, message);
                }
                if (CleanOutput(result.Output) == CleanOutput(test.Expected)) passed++;
            }
            return new(passed == tests.Length ? "Accepted" : "WrongAnswer", passed, tests.Length, started.ElapsedMilliseconds, message);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private async Task<(int ExitCode, string Output, string Error, bool TimedOut)> RunContainerAsync(string dir, string command, string input, int timeLimitMs, int memoryLimitMb)
    {
        var psi = new ProcessStartInfo("docker") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        string[] args = ["run", "--rm", "-i", "--network", "none", "--memory", $"{memoryLimitMb}m", "--cpus", "1", "--pids-limit", "32", "--cap-drop", "ALL", "--security-opt", "no-new-privileges", "--read-only", "--tmpfs", "/tmp:rw,exec,nosuid,size=64m", "-v", $"{dir}:/input:ro", Image, "sh", "-lc", command];
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Clamp(timeLimitMs + 1500, 1600, 12000)));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { try { process.Kill(true); } catch { } return (-1, "", "زمان اجرای برنامه بیش از حد مجاز شد.", true); }
        return (process.ExitCode, await stdout, await stderr, false);
    }
    private static string CleanOutput(string value)
    {
        var lines = value.Replace("\r", "").Split('\n').Select(x => x.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\n", lines).Trim();
    }
}
