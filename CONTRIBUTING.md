# Contributing

This repository supports Optimizely CMS 12 and CMS 13 from one implementation. The CMS 12 adapter targets .NET 8 and also works in .NET 10 hosts running CMS 12. The existing CMS 13 package targets .NET 10. Changes to the logger or execution lifecycle should preserve scope isolation, ordered fan-out, cancellation propagation, statistics cleanup, and the application's ordinary Microsoft logging registrations.

Build the frontend before building the solution. Installation, build, test, packaging, and optional Azurite/browser checks are documented in [README.md](README.md#build-and-test). Keep NuGet and npm lock files in version control and update them when changing dependencies.

Custom storage implementations should follow the contracts in the Core project. Persist each batch before acknowledging it, implement durable reconnect cursors, honor cancellation tokens, and support readers on another application instance. Use uniquely named temporary containers for integration tests.

A pull request should describe the behavior change and relevant validation. Avoid including generated frontend assets, build output, credentials, or test containers in commits. Each CMS adapter ships the generated Monaco assets inside its protected module archive.

## Release configuration

The GitHub workflow runs on pull requests and branch pushes. It installs the .NET 8 and .NET 10 runtimes, selects the .NET 10 SDK, and uses the pinned GitVersion tool with full Git history. `GitVersion.yml` starts at `0.1.0`. The default branch uses its major/minor/patch version. Other branches append `-ci.<commits-since-version-source>.g<12-character-sha>` so each commit can publish a distinct prerelease. The five package IDs, module resource directory and project dependencies share the resulting version. Update `CHANGELOG` in the commit to be released.

- Enable GitHub Actions and CodeQL advanced setup for this public repository. The build, Alloy, secret-scan and NuGet jobs use `contents: read`. CodeQL also uses `actions: read` and `security-events: write`. The default-branch release job alone uses `contents: write` to create the tag and release.
- Configure `NUGET_ORG_API_KEY` for the `production` environment or as a repository Actions secret. Use a NuGet.org key permitted to push the five `DavidHome.Optimizely.JobLogger*` package IDs and new versions. The production environment must allow the branch pushes intended to publish. The release uses the workflow's `GITHUB_TOKEN`.
- Both Alloy matrix jobs download the tested Actions artifact by ID, verify its checksums and use it as their local NuGet feed before launching Chromium and Firefox. Publication additionally depends on passing native TRX results with Azure tests on each framework, CodeQL for C# and JavaScript, and a redacted Gitleaks history scan. CodeQL errors and findings with security severity of 7 or higher fail the gate.
- Per-ref queuing lets the next default-branch build calculate its version after the preceding release tag exists. Stable builds use a zero assembly revision, and a rerun reuses the numeric release tag on its exact commit. Before publishing a stable version, the workflow checks the tag's commit. A rerun skips NuGet packages whose installable contents already match, and skips a published release with the same tag and commit. A different existing package or tag stops the run. If NuGet.org is still indexing a partial upload, retry after it appears in the feed.

The local release-policy tests use simulated GitHub and NuGet responses. Run them with `python3 -m unittest discover -s .github/scripts -p 'test_*.py'`. For package validation with an explicit version, pass `-p:Version=<version>` to both the Release build and pack, then run `python3 tests/packaging/verify.py artifacts/packages --version <version> --commit <sha> --write-checksums`.
