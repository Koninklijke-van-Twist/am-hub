using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AMHub.Configuration;
using AMHub.Services.Finance;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

internal static class AssignmentChecks
{
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    public static async Task RunAsync()
    {
        var options = new Monitor(new FinanceOptions { ApiKey = "test", BaseUrl = "https://mimir.test/api/", Company = "KVT" });
        var path = Path.Combine(Path.GetTempPath(), "assignment-checks-" + Guid.NewGuid().ToString("N"));
        var env = new EnvironmentStub(path);
        var first = new FinanceAssignmentStore(env, options, TimeProvider.System);
        var second = new FinanceAssignmentStore(env, options, TimeProvider.System);
        var project = FinanceAssignmentKey.Project("J1");
        var contract = FinanceAssignmentKey.Contract("J1");
        Check(project != contract, "Project and contract namespaces must not collide");
        var lineA = new InstallmentLine { ContractType = "Onderhoud", ContractNumber = "CT1", ContractLineNumber = 0, LineNumber = 1 };
        var lineB = new InstallmentLine { ContractType = "Onderhoud", ContractNumber = "CT1", ContractLineNumber = 0, LineNumber = 2 };
        Check(FinanceAssignmentKey.Installment(lineA) != FinanceAssignmentKey.Installment(lineB)
            && FinanceAssignmentKey.Installment(new()) is null, "Use complete composite keys, never descriptions or row positions");
        var initial = await first.ReadAsync();
        Check(initial.Version == 0 && initial.Assignments.Count == 0, "Empty assignment store");
        var saved = await first.UpdateAsync(new Dictionary<string, long> { [project] = 0, [contract] = 0 }, "AL", "Alice", "actor-one");
        Check(saved.Version == 1 && saved.Assignments[project].Code == "AL" && saved.Assignments[project].ChangedBy == "actor-one", "Atomic bulk save with actor");
        var restored = await second.ReadAsync();
        Check(restored.Assignments[project] == saved.Assignments[project], "Another store/process instance sees durable assignments");
        var conflict = false;
        try { await second.UpdateAsync(new Dictionary<string, long> { [project] = 0, [FinanceAssignmentKey.Project("NEW")] = 0 }, "BO", "Bob", "actor-two"); }
        catch (FinanceAssignmentConflictException) { conflict = true; }
        Check(conflict && !(await first.ReadAsync()).Assignments.ContainsKey(FinanceAssignmentKey.Project("NEW")), "Conflict must reject the entire bulk change");
        var cleared = await first.UpdateAsync(new Dictionary<string, long> { [project] = 1 }, null, null, "actor-two");
        Check(cleared.Assignments[project].Code is null && cleared.Assignments[project].Revision == 2, "Removal must retain revision to prevent ABA overwrites");
        await Task.WhenAll(first.UpdateAsync(new Dictionary<string, long> { [FinanceAssignmentKey.Project("X")] = 0 }, "AL", "Alice", "a"),
            second.UpdateAsync(new Dictionary<string, long> { [FinanceAssignmentKey.Project("Y")] = 0 }, "BO", "Bob", "b"));
        var combined = await first.ReadAsync();
        Check(combined.Assignments.ContainsKey(FinanceAssignmentKey.Project("X")) && combined.Assignments.ContainsKey(FinanceAssignmentKey.Project("Y")), "Concurrent instances must not lose independent updates");
        var file = Directory.GetFiles(Path.Combine(path, "App_Data"), "finance-assignments-*.json").Single();
        using (var json = JsonDocument.Parse(await File.ReadAllTextAsync(file)))
        {
            var history = json.RootElement.GetProperty("History");
            Check(history.GetArrayLength() == 5 && history[0].GetProperty("Batch").GetString() == history[1].GetProperty("Batch").GetString(), "Audit history groups bulk rows and records clears");
        }
        var selection = new FinanceRowSelection();
        selection.SelectAll([project, contract], true);
        selection.RestrictTo([contract]);
        Check(selection.Count == 1 && !selection.Contains(project), "Changing filters removes hidden selections");
        selection.SelectAll([contract], false);
        Check(selection.Count == 0, "Select-all checkbox can clear the visible selection");

        var apiCalls = 0;
        using var handler = new Handler(async request =>
        {
            apiCalls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var root = body.RootElement;
            Check(root.GetProperty("table").GetString() == "AppSalesPerson" && root.GetProperty("select").EnumerateArray().Select(field => field.GetString())
                .SequenceEqual(new[] { "Code", "Name", "Privacy_Blocked" }), "Load only necessary AppSalesPerson fields with Code key");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":[{"Code":"AL","Name":"Alice","Privacy_Blocked":false},{"Code":"BO","Name":"Bob","Privacy_Blocked":true}]}""", Encoding.UTF8, "application/json") };
        });
        var directory = new FinanceStaffDirectory(new Factory(handler), options, TimeProvider.System);
        var people = await directory.GetAsync();
        await directory.GetAsync();
        Check(apiCalls == 1 && people.Count == 1 && people[0].Code == "AL", "Cache directory and exclude privacy-blocked people");

        using var provider = new ServiceCollection().BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var contracts = new FinanceContractOverview(scopes, env, options, TimeProvider.System, NullLogger<FinanceContractOverview>.Instance);
        var trials = new TrialWorkOrderOverview(scopes, env, options, TimeProvider.System, NullLogger<TrialWorkOrderOverview>.Instance);
        var corrective = new CorrectiveWorkOrderOverview(scopes, env, options, TimeProvider.System, NullLogger<CorrectiveWorkOrderOverview>.Instance);
        var installments = new InstallmentOverview(scopes, env, options, TimeProvider.System, NullLogger<InstallmentOverview>.Instance);
        var auth = new Auth();
        var staffStore = new FinanceStaffSettingsStore(env, options, TimeProvider.System);
        var bbAccess = new AMHub.Services.HubManagement.BbAccessService(auth,
            new AMHub.Services.HubManagement.BbAccessSettingsStore(env, options, TimeProvider.System), directory,
            new FinanceCurrentAssignee(auth, new Factory(handler), options));
        var staffSettings = new FinanceStaffSettingsService(auth, staffStore, directory, bbAccess);
        var service = new FinanceAssignmentService(auth, first, staffSettings, contracts, trials, corrective, installments);
        var denied = false;
        try { await service.ReadAsync(); } catch (UnauthorizedAccessException) { denied = true; }
        Check(denied, "Anonymous users cannot read assignments");
        auth.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "actor-three")], "test"));
        var identityLookups = 0;
        using (var identityHandler = new Handler(async request =>
        {
            Interlocked.Increment(ref identityLookups);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            Check(body.RootElement.GetProperty("table").GetString() == "SalesPersonCard"
                && body.RootElement.GetProperty("filter").GetString() == "E_Mail eq 'alice@example.test'", "Resolve current user through BC email, never display name");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"value":[{"Code":"AL","E_Mail":"ALICE@example.test"},{"Code":"WRONG","E_Mail":"bob@example.test"}]}""", Encoding.UTF8, "application/json") };
        }))
        {
            var identity = new FinanceCurrentAssignee(auth, new Factory(identityHandler), options);
            Check((await identity.GetCodesAsync()).Length == 0, "Missing email cannot match arbitrary staff");
            auth.User = new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "actor-three"), new Claim("preferred_username", "alice@example.test")], "test"));
            var mine = await identity.GetCodesAsync();
            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => identity.GetCodesAsync()));
            Check(identityLookups == 1, "Repeated and concurrent code lookups in the same session must reuse one Mimir response");
            var returnedCodes = await identity.GetCodesAsync(); returnedCodes[0] = "MUTATED";
            Check((await identity.GetCodesAsync()).Single() == "AL", "Returned arrays cannot alter cached identity codes");
            var otherUser = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "other-user"), new Claim("preferred_username", "alice@example.test")], "test"));
            await identity.GetCodesAsync(otherUser);
            Check(identityLookups == 2, "A changed authenticated identity triggers a new lookup");
            await new FinanceCurrentAssignee(auth, new Factory(identityHandler), options).GetCodesAsync();
            Check(identityLookups == 3, "A new session must not reuse another session's identity cache");
            Check(mine.SequenceEqual(new[] { "AL" }), "Match BC email ignoring case and reject unrelated response rows");
            Check(FinanceCurrentAssignee.Matches(true, mine, new("AL", "Alice", 1, "actor", DateTimeOffset.UtcNow))
                && !FinanceCurrentAssignee.Matches(true, mine, new("BO", "Alice", 1, "actor", DateTimeOffset.UtcNow))
                && !FinanceCurrentAssignee.Matches(true, mine, null)
                && FinanceCurrentAssignee.Matches(false, mine, null), "My assignments filter uses code, excludes unassigned rows and supports toggling off");
        }
        denied = false;
        try { await service.AssignAsync(new Dictionary<string, long> { [project] = 2 }, "AL"); }
        catch (InvalidOperationException) { denied = true; }
        Check(denied, "Cannot write arbitrary keys absent from published finance data");
        ((ClaimsIdentity)auth.User.Identity!).AddClaim(new Claim("email", "llissenberg@kvt.nl"));
        var scope = options.CurrentValue.BaseUrl.TrimEnd('/') + "|" + options.CurrentValue.Company;
        var visibleContract = FinanceAssignmentKey.Contract("VISIBLE");
        typeof(FinanceContractOverview).GetField("state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(contracts, new ContractOverviewState(new(scope, DateTimeOffset.UtcNow, ["VISIBLE"]), false, null));
        Check((await staffSettings.GetAllowedAsync()).Count == 0, "Empty BB settings allow nobody");
        denied = false;
        try { await service.AssignAsync(new Dictionary<string, long> { [visibleContract] = 0 }, "AL"); }
        catch (InvalidOperationException) { denied = true; }
        Check(denied, "Server rejects BC staff until explicitly enabled in BB");
        await staffSettings.SetAsync("AL", true);
        Check((await new FinanceStaffSettingsStore(env, options, TimeProvider.System).ReadAsync()).Codes.SequenceEqual(new[] { "AL" }), "BB settings survive a restart");
        var assigned = await service.AssignAsync(new Dictionary<string, long> { [visibleContract] = 0 }, "AL");
        Check(assigned.Assignments[visibleContract].Code == "AL" && assigned.Assignments[visibleContract].ChangedBy == "actor-three",
            "Authenticated assignments validate against published rows and record the stable actor ID");
        denied = false;
        try { await service.AssignAsync(new Dictionary<string, long> { [visibleContract] = 1 }, "BO"); }
        catch (InvalidOperationException) { denied = true; }
        Check(denied && (await first.ReadAsync()).Assignments[visibleContract].Code == "AL", "Blocked/unknown staff cannot be assigned");
        var sharedSnapshot = new TrialWorkOrderSnapshot(scope, DateTimeOffset.UtcNow, [new("SHARED", null, "K1", 0m, "Correctief")]);
        typeof(TrialWorkOrderOverview).GetField("state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(trials, new TrialWorkOrderState(sharedSnapshot, false, null));
        typeof(CorrectiveWorkOrderOverview).GetField("state", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(corrective, new TrialWorkOrderState(sharedSnapshot, false, null));
        var sharedKey = FinanceAssignmentKey.Project("SHARED");
        var shared = await service.AssignAsync(new Dictionary<string, long> { [sharedKey] = 0 }, "AL");
        Check(shared.Assignments[sharedKey].Revision == 1, "Same project in both tabs has exactly one assignment");
        var removed = await service.AssignAsync(new Dictionary<string, long> { [sharedKey] = 1 }, null);
        Check(removed.Assignments[sharedKey].Code is null, "Authenticated user can remove assignment");
        using (var switchHandler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent("""{"value":[{"Code":"AL","E_Mail":"alice@example.test"}]}""", Encoding.UTF8, "application/json") })))
        {
            var switchStore = new AMHub.Services.HubManagement.HubSwitcherSettingsStore(env, options, TimeProvider.System);
            var switchIdentity = new FinanceCurrentAssignee(auth, new Factory(switchHandler), options);
            var switchService = new AMHub.Services.HubManagement.HubSwitcherSettingsService(auth, switchStore, directory, switchIdentity, bbAccess);
            Check(!await switchService.CanSwitchAsync(), "Empty general settings hide the hub switcher");
            await switchService.SetAsync("AL", true);
            Check(await switchService.CanSwitchAsync(), "Only the selected employee matched by login email may switch hubs");
            Check((await new AMHub.Services.HubManagement.HubSwitcherSettingsStore(env, options, TimeProvider.System).ReadAsync()).Codes.Single() == "AL", "Hub switch permission survives restart");
            await switchService.SetAsync("AL", false);
            Check(!await switchService.CanSwitchAsync(), "Revoked switch permission is checked again");
            var unknownRejected = false;
            try { await switchService.SetAsync("UNKNOWN", true); } catch (ArgumentException) { unknownRejected = true; }
            Check(unknownRejected, "General settings only accept known BC staff");
            await switchStore.SetAsync("OTHER", true, "test");
            Check(!await switchService.CanSwitchAsync(), "A different employee does not inherit hub switch access");
        }
        await staffSettings.SetAsync("AL", false);
        Check((await staffSettings.GetAllowedAsync()).Count == 0 && (await first.ReadAsync()).Assignments[visibleContract].Code == "AL",
            "Removing allowed staff preserves existing assignments");
        denied = false;
        try { await service.AssignAsync(new Dictionary<string, long> { [sharedKey] = 2 }, "AL"); }
        catch (InvalidOperationException) { denied = true; }
        Check(denied, "An old browser selection cannot assign removed staff");
        await Task.WhenAll(staffStore.SetAsync("A", true, "actor"),
            new FinanceStaffSettingsStore(env, options, TimeProvider.System).SetAsync("B", true, "actor"));
        Check((await staffStore.ReadAsync()).Codes.SequenceEqual(new[] { "A", "B" }), "Concurrent BB additions retain both changes");
        var settingsFile = System.IO.Directory.GetFiles(Path.Combine(path, "App_Data"), "finance-staff-settings-*.json").Single();
        await File.WriteAllTextAsync(settingsFile, "broken");
        denied = false;
        try { await staffSettings.GetAllowedAsync(); } catch (JsonException) { denied = true; }
        Check(denied && await File.ReadAllTextAsync(settingsFile) == "broken", "Unreadable BB settings fail closed without losing configuration");
        // Corruption must fail closed, not reset existing assignments.
        await File.WriteAllTextAsync(file, "broken");
        var failed = false;
        try { await second.UpdateAsync(new Dictionary<string, long> { [project] = 2 }, "BO", "Bob", "actor"); }
        catch (JsonException) { failed = true; }
        Check(failed && await File.ReadAllTextAsync(file) == "broken", "Never overwrite unreadable persistent assignments");
        Console.WriteLine("Assignment checks passed: durable keys, audit, bulk atomicity, conflicts, concurrent instances, selection, directory and authentication.");
    }

    sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    { public HttpClient CreateClient(string name) => new(handler, false); }
    sealed class Auth : AuthenticationStateProvider
    {
        public ClaimsPrincipal User { get; set; } = new(new ClaimsIdentity());
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(User));
    }
}
