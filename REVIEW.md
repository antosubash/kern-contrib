# Review guide

Each pull request gets one full review for bugs, maintainability and code reuse. [RULES.md](RULES.md) is the single source of truth for the rules (with [AGENTS.md](AGENTS.md) providing agent workflow context); this file says how to judge a change against them.

## Labels

**Important** blocks the merge. A finding is Important only if the change does one of these:

- Weakens security or leaks a secret or private field through any way out: responses, logs, traces, error pages, queues, live connections or admin screens.
- Loses or alters stored data, breaks an existing PostgreSQL schema or migration, or fails to isolate test databases across parallel test processes.
- Introduces global or static mutable state, leaks state across requests/jobs/tests, or bypasses scoped dependencies.
- Assumes a single machine (node-local mutable state across requests or workers, sticky sessions, host-clock-dependent cross-node leases, unfenced worker heartbeats/acks, or uncoordinated in-process scheduling for cluster-wide work).
- Gives a wrong result, crashes, hangs, deadlocks (e.g., sync-over-async), or repeats work in a case a user can reach, including dropped connections, retries and concurrent requests.
- Silently ignores unknown settings, options, input fields or names instead of refusing or warning about them.
- Reports only the first startup/wiring problem instead of reporting all startup problems before the first request.
- Breaks the Inertia protocol (initial HTML vs `X-Inertia` JSON, `Vary: X-Inertia`, `409` version mismatch, `302 -> 303` on non-GET redirects, partial reloads, or HTML escaping of `data-page`).
- Breaks a rule in [RULES.md](RULES.md) or a shared contract in the plan.
- Adds a NuGet or npm package without meeting Rule 6 (widely used, released in the last 12 months, suitable license) or without recording the decision in `docs/decisions.md`.
- Copies logic that .NET, ASP.NET Core, Kern or an installed package already has, or wraps a package only to rename its API.
- Tells the reader something untrue in the documentation or leaves guide examples untested.
- Leaves something on a page that a person cannot see, reach or use, on a phone or with a keyboard. See [Pages](#pages).

**Nit** is everything else worth saying: naming, wording, style, optional tidying. Report at most five.

**Pre-existing** is a bug that is older than the pull request.

## Evidence

- Give the file, the line, and the input or steps that cause the failure. Without these, drop the finding.
- Name the type of bug and list every other place in the change that has it.
- If nothing is Important, say so plainly.

## Always check

- Zero global/static mutable state; process-local and test time comes from `TimeProvider` (never `DateTime.Now`/`UtcNow` or `DateTimeOffset.Now`/`UtcNow`), while cross-node production leases and expirations use the authoritative database or Redis clock (Rule 13).
- Multi-node safe by default: no sticky-session or single-machine assumptions; cross-node leases use fencing tokens and the database/Redis clock in production, and cluster-wide work uses deduplicated durable queues/workflows rather than in-process timers.
- All application wiring is explicit and centralized under `Bootstrap/AppOptions.cs` (with `Bootstrap/` partial files or helpers allowed when approaching the 600-line cap), and startup validation collects and reports every problem at once before the first request.
- Unknown settings, options, input fields and names are refused or warned about, never silently ignored.
- Bad inputs are tested alongside good inputs: blank, wrong type, unknown fields, too long, too large.
- A bug fix has a test that fails without it.
- Every subsystem has a test fake, and all drivers pass one shared test suite.
- No `Task.Result`, `Task.Wait()`, `.GetAwaiter().GetResult()`, `async void`, direct `new HttpClient()`, or `Assembly.GetTypes()`.
- `CancellationToken` is propagated through every async I/O boundary.
- Every new package is recorded in `docs/decisions.md` with its reason, license, and release check.
- A feature is exercised by `samples/Kern.Playground` before being marked finished.
- Benchmarks have been run after creating a new feature to verify there are no performance regressions.
- Files and tests are named after their subject, never after a phase, round or ticket.
- `RULES.md`, `AGENTS.md`, `docs/decisions.md`, READMEs and guides still match the code.

## Pages

Do this when a change adds a page or changes what one shows (including in `samples/Kern.Playground`), also through a shared component, a layout or a stylesheet. Reading the code is not enough: open the page in the running app.

**How**

- Look at 360 (phone), 768 (tablet) and 1280 pixels (desktop) wide. Use a browser that acts as a phone at 360, with touch.
- Look in the light and the dark theme, at least at phone and desktop width.
- Use data that strains the page: a long title, a long word without spaces, an empty list, a long list, a refused form and, where it applies, slow or failed work.
- Go through the whole task, not only the page: how a person gets there, does it and gets back.
- Take screenshots at phone and desktop width and look at each one. Do not commit them.
- Say in the review summary which pages, widths and themes you looked at. If you could not run the app, say that instead.

**Important**

- The page scrolls sideways. A wide table or code block scrolls inside its own box, or its rows stack.
- Text or a control is cut off, covered or off the screen. A dialog or menu that is taller than the screen scrolls and can be closed.
- An action works only with a mouse, for example on hover.
- A control is smaller than 24 by 24 CSS pixels and close to another one.
- A field or an icon button has no accessible name, focus cannot be seen, or text is too faint to read in either theme (under 4.5 to 1, or 3 to 1 for large text).
- A refused form does not say what is wrong where the person can see it, or an action can be sent twice while it runs.

**Nit:** spacing, alignment, wording and layout that works but could be nicer. A change of layout or of the steps of a task that is a matter of taste is the maintainer's choice.

## Do not report

- What CI already checks, such as formatting (`dotnet format`), analyzer warnings and compiler types.
- Lock files and build output (`bin/`, `obj/`, `package-lock.json`, `dist/`).
- Test code that breaks a rule on purpose to verify enforcement.
- Limits that `RULES.md`, `docs/decisions.md` or the plan states as deliberate.
- Findings already raised on the pull request, unless the fix is wrong.

## Rounds

- Fix every Important finding, including every other case of the same bug, then review again.
- Rounds two and three cover only what changed since the last round. Stop at the first round without Important findings.
- If Important findings remain after round three, stop. Rethink the approach or split the pull request.
- Fix Nits and Pre-existing findings when that is cheap, or open an issue. Never describe an unfixed security hole in public; tell the maintainer privately.
