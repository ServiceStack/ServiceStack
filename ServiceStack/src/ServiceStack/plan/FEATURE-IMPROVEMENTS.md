# ServiceStack accepted feature improvements

CORE-012 and CORE-013 are accepted, no other proposals are. Existing implementation and historical plans are not retroactively classified as newly accepted work.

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
