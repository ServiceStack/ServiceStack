# ServiceStack accepted feature improvements

CORE-007, CORE-012 and CORE-013 are accepted, no other proposals are. Existing implementation and historical plans are not retroactively classified as newly accepted work.

See [proposals](FEATURE-PROPOSALS.md), [existing capabilities](../FEATURES.md) and [acceptance workflow](../../FEATURES.md#planning-workflow).

For each explicitly accepted proposal, move its full record here with its stable ID and add:

- Decision reference, accepting maintainer and date.
- Agreed customer outcome, scope and exclusions.
- Owning project and participating projects.
- Implementation plan, compatibility/migration decisions and acceptance criteria.
- Status: Accepted, In progress, Implemented or Released; do not equate these states.
- Validation evidence, documentation changes and implementation revision.
- Release version and release-note link when confirmed.

After implementation, update FEATURES.md to describe the actual supported behavior and constraints. Keep this decision/implementation record for history.

## Shared decision for CORE-012 and CORE-013

Accepted by the user on 2026-12-25. Agreed with both records:

- **One base path.** All development endpoints for agents live under `/_dev`, owned by one plugin, `DevFeature`. Later features add to it instead of registering their own routes.
- **Development environment only**, using `IsDevelopmentEnvironment()` and not `DebugMode` or Debug builds. Nothing is registered or collected in any other environment, and no setting overrides this.
- **Enabled explicitly.** It is never on by default. Apps call `app.UseDevFeature()` in the Development section of `Program.cs`, before `UseServiceStack()`.
- **Local requests only.**
- **Not part of the App's API:** absent from metadata, API Explorer, OpenAPI and generated DTOs. Existing endpoints and responses do not change.
- **Attention first.** The purpose is to report whatever in the running App needs attention.
- **For AI agents.** Responses only include what an agent would act on. Leave out information that is only of interest to people.

## CORE-013: Development status endpoint

- Status: Implemented for v10.6.2; not yet released or used by a template.
- Validation: `DevFeatureTests` (18 passing on .NET 10), and a scratch App run with `dotnet watch` for Hot Reload, a rebuild without a restart, and Production. Startup exceptions stop Apps in DebugMode, so they are not reported by the endpoint.
- Owner: ServiceStack (`DevFeature`). Participants: ServiceStack.Common (`StartupTasks` records failures and completion) and ServiceStack.OrmLite (`Migrator.GetPendingMigrations()`, which is read-only).
- Scope: `/_dev` and `/_dev/status`. Pending migrations are reported through a check the App adds to `DevFeature.Checks`, as ServiceStack does not reference OrmLite.
- Deferred: the bounded wait for a newer start, results of successful Startup Tasks, and enabling it in templates, which needs a release containing `DevFeature`.
- Left out as agents would not act on them: build IDs, process ID, environment, successful DTO results, trace IDs and error counts. A rebuild without a restart is reported under `attention` instead of by build identity.
- Requires .NET 8+ and a `WebApplication` host.

- Potential value: High for coding agents and scripts working against `dotnet watch`.
- Relative effort: Small.
- Confidence: High that the data exists; agent benefit has not been measured.
- Reviewed: 2026-12-25, by source inspection of this checkout and the local NetCoreTemplates; not prototyped.

### Problem and existing behavior

After an edit, an agent cannot easily tell whether the running app contains it, is still restarting, or failed to start. `StartedAt` and `StartUpErrors` are available in request info, but not with build identity, DTO generation results or pending migrations.

### Proposed outcome

One small Development-only JSON endpoint that answers "is my change live, and is the app healthy?"

### Bounded implementation approach

1. Report process start time, application assembly build identity, startup errors, Startup Task results, pending migrations and the last DTO generation result.
2. Allow a bounded wait for a start newer than a given time, so scripts do not poll or sleep.
3. Share result types with CORE-007's `check` report.

### Acceptance criteria if selected

- After a rebuild and restart, the build identity changes; without one, it does not.
- Failed Startup Tasks and pending migrations are reported by name.
- A stopped or restarting app is distinguishable from a healthy one by a documented client recipe.

### Alternatives and value check

Extending request info may be enough. An app that fails to compile or start cannot serve this endpoint, so CORE-007 and build output remain necessary.

### Compatibility, ownership and risks

Hot Reload can change code without a restart or a new assembly on disk, so the report must state what it can detect. Restrict to Development.

### Evidence

- [ServiceStack/ServiceStackHost.cs](../ServiceStackHost.cs)
- [ServiceStack/Host/Handlers/RequestInfoHandler.cs](../Host/Handlers/RequestInfoHandler.cs)
- [ServiceStack.Common/StartupTasks.cs](../../ServiceStack.Common/StartupTasks.cs)

## CORE-012: Development request explain

- Status: Implemented for v10.6.2; not yet released or used by a template.
- Owner: ServiceStack. Participant: ServiceStack.Server.
- Scope narrowed on 2026-12-25, as `/_dev` is for agents: report only input that was silently ignored, as warnings under `attention` in `/_dev/status`. That is AutoQuery filters that match nothing and unknown properties in JSON Request Bodies. It is always collected in Development, as nobody asks for an explanation of a response that looks right.
- Dropped unless agents turn out to need them: SQL and timings, resolved user, failed auth rules, the request header and `/_dev/requests/{traceId}`. The original record below describes that wider scope.
- AutoQuery: properties used by custom implementations or Query Filters are not reported, as they may use what AutoQuery does not. `AutoQueryFeature.IgnoreProperties` excludes intended ones. AutoQuery Data is not covered.
- JSON: covers APIs that use System.Text.Json, the default with `MapEndpoints()` and in all templates, using its type metadata to match what is bound. No ServiceStack.Text hook is needed. Values that cannot be converted already fail with a 400 there, so are not reported. APIs using ServiceStack.Text for requests are not covered. `HostConfig.IgnoreWarningsOnPropertyNames` excludes intended ones.
- Validation: `DevFeatureAutoQueryTests` and `DevFeatureTests` on .NET 10.

- Potential value: High: puts the reason for a wrong result in the response a coding agent or developer is already reading.
- Relative effort: Medium; most of the data exists in ProfilingFeature.
- Confidence: High on the gap; the effect on agent success has not been measured.
- Reviewed: 2026-12-25, by source inspection of this checkout and the local NetCoreTemplates; not prototyped.

### Problem and existing behavior

Several request mistakes return a normal response. `QueryDb<T>` properties that match nothing are skipped. In JSON bodies, properties the DTO does not have are skipped by default, and values that fail to convert are left unset with a trace warning unless `ThrowOnError` is enabled. `ProfilingFeature` captures SQL and timings, but no current template enables it and its results are read separately through an Admin UI API.

### Proposed outcome

In Development, a request can ask for an explanation of how it was handled, returned with or linked from its response: unrecognized or unconverted input, resolved user and failed auth rule, executed SQL with timings, and the exception with application stack frames first.

### Bounded implementation approach

1. Agree a request header and a JSON explain document, retrieved by trace ID so the original response body and generated clients are unchanged.
2. Collect input warnings during binding and AutoQuery matching, sharing CORE-006's matching code.
3. Join these with existing profiling entries by trace ID.
4. Enable it in Development in one template and document a curl example in its `AGENTS.md`.

### Acceptance criteria if selected

- A misspelled JSON property, an unconvertible value and an unmatched AutoQuery filter are each named in the explanation.
- Status, body and execution are the same with and without explain.
- It is unavailable outside Development and does not add measurable cost to requests that do not ask for it.
- Passwords, tokens and authorization headers are never included.

### Alternatives and value check

Enabling `ProfilingFeature` in templates and documenting its API is a smaller step, but does not report ignored input. Rejecting unknown input by default would break existing clients.

### Compatibility, ownership and risks

SQL parameters may hold personal data, so apply CORE-009's access rules. ServiceStack.Text would need an additive hook for unknown properties; `OnDeserializing` is configured per type. Other formats and custom binders may report less.

### Evidence

- [ServiceStack/ProfilingFeature.cs](../ProfilingFeature.cs)
- [ServiceStack.Server/AutoQueryFeature.cs](../../ServiceStack.Server/AutoQueryFeature.cs)
- [ServiceStack.Text/Common/DeserializeTypeRefJson.cs](../../../../ServiceStack.Text/src/ServiceStack.Text/Common/DeserializeTypeRefJson.cs)

## CORE-007: Headless project checks with machine-readable results

- Status: Implemented for v10.6.2; not yet released or used by a template. Accepted by the user on 2026-12-28.
- Validation: `AppCheckTests`, `AppTaskTests` and the `ServiceStack.Extensions.Tests` and `ServiceStack.Common.Tests` suites on .NET 10. Copies of `nextjs`, `next-saas`, `blazor-vue` and `mvc` on SQLite report nothing when unchanged, and `nextjs` reports an edited DTO, a missing column, a pending migration and startup exceptions. A copy of `nextjs` with a model of 26 differently typed columns also reports nothing on PostgreSQL 17 and MySQL 8.4 after its migrations are run, and reports a dropped column, a dropped table, a shortened column and a stopped database on both. Not run in an App on SQL Server, where only the Schema Diff itself is tested.
- Changed from the design below: `AdminDatabaseFeature` checks for pending migrations itself, so Apps don't register their `Migrator`. An App can replace it with its own `Checks["migrations"]`.
- Deferred: template changes (item 5), which need a release containing it.
- Owner: ServiceStack. Participants: ServiceStack.Common (`AppTasks`), ServiceStack.Server (schema check) and, after a release includes it, NetCoreTemplates.
- Agreed: out of date DTOs are a warning, an App's own checks are registered once on the AppHost for both `check` and `/_dev/status`, and the report is text with an optional JSON file.
- Potential value: High for CI and coding agents, which need one command with a reliable exit code.
- Relative effort: Medium; most checks already exist, running them at the right time without side effects is the main work.
- Confidence: High for the checks, medium for the startup changes until prototyped.
- Customer validation needed: whether coding agents use it unprompted, and whether it finds problems that building and testing miss.
- Reviewed: 2026-12-28, by source inspection of this checkout and the local NetCoreTemplates; not prototyped.

### Problem and existing behavior

An agent that changes a data model or DTO can finish with a project that builds but has a migration that was never run, a table that doesn't match its model or DTOs that are out of date. Each can be found today, but in different places: startup logs, `LogSchemaDiff`, `/_dev/status` and the Git diff after the App regenerates its DTOs. All of them need a running App.

The operations exist: `StartUpErrors`, `Migrator.GetPendingMigrations()`, `GetSchemaDiff()` and `GenerateDtos()`. Three things stop them from being combined in an App Task today:

- **App Tasks run too early or too late.** All 16 reviewed templates call `AppTasks.Run()` in `ConfigureAppHost`, before plugins load and APIs are registered, and it exits the process when it finishes. Otherwise tasks run in `OnApplicationStarted`, after the server is listening, which fails when the App is already running on that port, and after hosted services like Background Jobs have started.
- **Startup exceptions are thrown** in Development, so the App stops at the first one, before any task that could report it.
- **Starting an App can change it.** All 16 templates create and seed an empty database on startup, after `AppTasks.Run()`.

### Proposed outcome

```sh
dotnet run --AppTasks=check
```

This prints what needs attention, and exits with `0` when there are no errors:

```
check: 1 error, 2 warnings

ERROR migrations: Migration1002 has not been run
      Run: npm run migrate
WARN  dtos: ../MyApp.Client/lib/dtos.ts is out of date
      Run: dotnet run --AppTasks=dtos
WARN  schema: Not checked, as there are migrations that have not been run
```

`--AppTasks=check:check.json` also writes the result to a file. It uses the same fields as `/_dev/status`, so agents only need to learn one format:

```json
{
  "ok": false,
  "checked": ["startup", "migrations"],
  "attention": [
    { "severity": "error", "source": "migrations", "message": "Migration1002 has not been run", "hint": "Run: npm run migrate" }
  ]
}
```

A second task, `--AppTasks=dtos`, updates DTOs without the App needing to be running.

### Checks

| Check | Reports | Severity | Not checked when |
| --- | --- | --- | --- |
| `startup` | Exceptions from the AppHost, its configuration and plugins | Error | Never |
| `migrations` | OrmLite migrations that have not been run | Error | The App hasn't registered its `Migrator` |
| `schema` | Tables or columns of a model that are missing from its database | Error | There are pending migrations, or `AdminDatabaseFeature` isn't registered |
| `schema` | Other differences, e.g. column types, defaults, indexes and extra columns | Warning | As above |
| `dtos` | DTO files that differ from what the App would generate | Warning | There are no DTO files, or none belong to this App |
| App checks | Anything the App adds, e.g. pending EF Core migrations | Set by the App | |

When there are startup errors only those are reported, as the other results can't be trusted. A check that couldn't run is a warning and is left out of `checked`, so a skipped check never looks like a pass. A check that throws is an error.

**Avoiding false alarms**

- **Schema:** use `GetSchemaDiff()` as is. It already compares column types as the database reports them, ignores the ASP.NET Core Identity and EF Core tables, and is tested against each supported database. Only missing tables and columns are errors, as these always break queries. Don't report `IndexNotInModel`, as adding an index by hand is valid.
- **DTOs:** ignore the `Date` and `Version` headers and line endings. `GenerateDtos()` currently only ignores `Date`, so every upgrade of ServiceStack would otherwise report all DTOs as out of date.
- **DTO location:** 12 of the 15 templates that generate DTOs pass a `Directory` inside a Startup Task, which `check` can't see. Without it, the DTOs of these templates wouldn't be found.
- **DTO URLs:** DTO files are matched to the App by the URL it's listening on, which isn't known before the server starts. Use the configured URLs instead, and report files that were skipped because their URL didn't match.

### Bounded implementation approach

1. **Tasks that run after initialization.** Add `AppTasks.RegisterAfterInit(name, task)`. `AppTasks.Run()` runs the tasks before it, then lets the App continue to start. The remaining tasks run at the end of AppHost initialization, before the server and its hosted services start, then the process exits. Tasks keep running in the order given, so `migrate;check` works, and an existing task listed after one of these runs after initialization too. The timing and exit codes of existing tasks don't change. `check` is only registered when it's one of the tasks being run, so `--AppTasks=migrate` still succeeds in an App without any tasks.
2. **Collect startup exceptions** when running `check`, instead of stopping at the first one.
3. **Share checks with `/_dev/status`.** Move `Checks` from `DevFeature` to the AppHost, so an App registers a check once for both. `DevFeature.Checks` hasn't been released, so do this before v10.6.2.
4. **DTO options.** Add `NativeTypesFeature.GenerateDtosOptions` as the default for `GenerateDtos()`, and a `CheckOnly` option that writes nothing.
5. **Templates**, after a release includes it: add `"check:app": "dotnet run --AppTasks=check"` to `MyApp/package.json`, move the DTO directory to the plugin option, register the `Migrator` check, skip creating the empty database when running `check`, and tell agents to run it in `AGENTS.md`. Don't name it `check`, which 11 templates already use in `MyApp.Client` for linting and type checks.

Items 1 and 2 are the riskiest and should be prototyped first, with a copy of the `nextjs` template.

### Acceptance criteria if selected

- Exits with `0` only when there are no errors. Warnings don't change the exit code.
- Doesn't write project files, run migrations, listen on a port or start hosted services. It works while the App is running on its usual port.
- Reports errors for a missing column, a pending migration and a plugin that throws, and a warning for a changed DTO, each in a new template project, and reports nothing in an unchanged one.
- An unchanged project reports no schema differences on SQLite, PostgreSQL, MySQL and SQL Server.
- `migrate`, `migrate.new`, `migrate.revert` and `prerender` keep their timing, arguments and exit codes.
- `dtos` output is identical to the running App's, including AutoQuery and AutoGen APIs.
- No new endpoints, packages, build steps or analyzers.

### Limits to document

- A project that doesn't compile, or throws outside of ServiceStack such as in `Program.cs`, exits with an error before `check` runs. An existing report file is deleted first when possible, but a compile error leaves it, so rely on the exit code.
- Plugins that create their own tables or files when the App starts still do, e.g. AI Chat writes its `App_Data/chat` provider files. Plugins that load asynchronously (`IRequireLoadAsync`) aren't loaded, as that happens when the server starts. Reading the Schema Diff can create temporary tables.
- Existing Apps that create an empty database on startup will also do so with `check`, unless they add the same condition as the templates.
- On Windows, `dotnet run` can't rebuild an App that's running. Use `/_dev/status` there, or stop the App first.
- In CI, use `--AppTasks=migrate;check` with a new database.

### Alternatives and value check

- **A script that starts the App and calls `/_dev/status`** works for startup errors and migrations, but needs port, process and timeout handling, and Development.
- **An integration test** in each template could run the same checks with `dotnet test`. It needs no new timing for App Tasks, but tests use their own database, so they can't find a migration that wasn't run on the developer's.
- **Running at `OnApplicationStarted`**, as App Tasks do now, avoids item 1 but fails when the App is already running, which is the usual case for an agent.

### Compatibility, ownership and risks

`ServiceStack.Common` owns `AppTasks`, `ServiceStack` owns `check`, startup errors and DTOs, and `ServiceStack.Server` adds the schema check. `ServiceStack` doesn't reference OrmLite, so the App adds the migrations check, as it does for `/_dev/status`. The exit code stays the 1-based index of the task that failed; the report says why.

The main risk is Apps with custom startup code after `AppTasks.Run()`, which didn't run for App Tasks before and will for `check`. Existing tasks aren't affected.

### Evidence

- [ServiceStack.Common/AppTasks.cs](../../ServiceStack.Common/AppTasks.cs)
- [ServiceStack/AppHostBase.NetCore.cs](../AppHostBase.NetCore.cs) (`OnApplicationStarted`)
- [ServiceStack/ServiceStackHost.cs](../ServiceStackHost.cs) (`OnStartupException`)
- [ServiceStack/DevFeature.cs](../DevFeature.cs)
- [ServiceStack/NativeTypes/GenerateDtos.cs](../NativeTypes/GenerateDtos.cs)
- [ServiceStack.Server/AdminDatabaseFeature.cs](../../ServiceStack.Server/AdminDatabaseFeature.cs)
- [ServiceStack.OrmLite/OrmLiteSchemaDiff.cs](../../../../ServiceStack.OrmLite/src/ServiceStack.OrmLite/OrmLiteSchemaDiff.cs)
- [ServiceStack.OrmLite/Migrator.cs](../../../../ServiceStack.OrmLite/src/ServiceStack.OrmLite/Migrator.cs) (`GetPendingMigrations`)
- [Tests: AppTaskTests.cs](../../../tests/ServiceStack.Common.Tests/AppTaskTests.cs)
- [Public docs: app-tasks.md](../../../../../docs.servicestack.net/MyApp/_pages/app-tasks.md)
