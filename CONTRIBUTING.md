# Contributing

1. Install the .NET SDK (8.0 or later) and Python 3.
2. `dotnet test` must pass.
3. Do not edit files under `src/RestoreHub.Sdk/Generated`. Update `spec/openapi.json` and run `python3 tools/generate.py`, then commit both.
4. Keep the main package `netstandard2.0`-compatible and free of new dependencies.
5. Tests must not hit the network; use `FakeHandler`.
6. Add a line to `CHANGELOG.md` under Unreleased.
