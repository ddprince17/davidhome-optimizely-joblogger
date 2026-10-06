# Contributing

This repository targets Optimizely CMS 13 and .NET 10. Changes to the logger or execution lifecycle should preserve scope isolation, ordered fan-out, cancellation propagation, statistics cleanup, and the application's ordinary Microsoft logging registrations.

Build the frontend before building the solution. Installation, build, test, packaging, and optional Azurite/browser checks are documented in [README.md](README.md#build-and-test). Keep NuGet and npm lock files in version control and update them when changing dependencies.

Custom storage implementations should follow the contracts in the Core project. Persist each batch before acknowledging it, implement durable reconnect cursors, honor cancellation tokens, and support readers on another application instance. Use uniquely named temporary containers for integration tests.

A pull request should describe the behavior change and relevant validation. Avoid including generated frontend assets, build output, credentials, or test containers in commits. The CMS NuGet package includes the generated Monaco assets inside its protected module archive.
