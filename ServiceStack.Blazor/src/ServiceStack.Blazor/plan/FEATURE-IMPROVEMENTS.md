# ServiceStack.Blazor accepted feature improvements

Reviewed 2026-11-11. The maintainer requested a review and creation of feature/planning documentation. That authorizes this catalog, not implementation of its recommendations, which are only accepted when listed below.

Existing components, security protections, historical implementation notes and sample applications are cataloged in [FEATURES.md](../FEATURES.md); they are not retroactively entered as newly accepted roadmap work. The two reproduced concerns are recorded for investigation in [FEATURE-PROPOSALS.md](FEATURE-PROPOSALS.md).

## Acceptance and implementation record

After explicit acceptance of a bounded scope, move the complete proposal here with its original `BLAZOR-###` ID and record:

- Accepting maintainer, date and decision/request reference.
- Customer outcome, agreed scope, exclusions, canonical owner and participating projects.
- Source baseline, implementation plan, compatibility/migration decisions and acceptance criteria.
- Status: Accepted → In progress → Implemented → Released, recorded separately.
- Tests actually executed, browser/hosting/target combinations, security/authorization boundaries, documentation/example changes and implementation revision.
- Published version and release-note/tag evidence when release availability is confirmed.

Leave a decision link in proposals, update the feature inventory when behavior changes, and link cross-project participants to the canonical owner. Rejected/deferred ideas stay in proposals with their disposition. See the [catalog maintenance rules](../FEATURES.md#catalog-and-planning-maintenance) and [suite workflow](../../../../ServiceStack/src/FEATURES.md#planning-workflow).

## BLAZOR-004: Accessible overlays, comboboxes and keyboard lifetimes

- **Status:** Implemented, not released. Accepted by the maintainer on 2026-12-30.
- **Scope:** Focus, `Tab` and `Escape` in dialogs (`DialogFocus`, used by `ModalDialog`, `SlideOver`, `AutoCreateForm`, `AutoEditForm` and `FilterColumn`), sorting, filtering and selecting rows in `DataGrid` with the keyboard, correct ids and states in `Autocomplete`, unique ids in `ConfirmDelete`, and removing `AutoQueryGrid`'s key handler when it's disposed.
- **Exclusions:** Screen reader testing, and changing combobox behavior.
- **Compatibility:** Column headings are still `<td>`, with `role="columnheader"`, to keep the styles of existing Apps. Dialogs still work with a mouse in Apps with an older `servicestack-blazor.js`. Changes to `servicestack-blazor.js` also need to be copied to the two test projects that have their own.
- **Tests:** Keyboard tests in Chrome with Blazor Server on .NET 10. There are no automated tests in this repo for it.

The same request also accepted `Tabs`, CSV and Copy URL buttons in `AutoQuerySchema`, and including the component docs in the NuGet package.

Also accepted on 2026-12-30: `AutoQuerySchema` asks before discarding changes when its form is closed with `Escape`, its close button or by clicking outside of it.
