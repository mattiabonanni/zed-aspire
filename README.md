# Aspire for Zed

Debug .NET Aspire apps in Zed. One F5 runs the AppHost and debugs every project it starts, with breakpoints in startup code working. The Aspire dashboard opens in your browser, already logged in. Stopping the session stops the projects, the AppHost and Aspire's containers.

## Requirements

- macOS on Apple Silicon (the only supported platform for now)
- .NET 10 or newer SDK (includes the runtime with ASP.NET Core the helper needs)
- Docker or Podman, if the app uses containers
- Aspire 13.0 or newer (tested on 13.0.0 and 17.0.0)

## Setup

1. Install the "Aspire" extension in Zed. It downloads the helper and netcoredbg by itself.
2. Add this once to Zed's global `debug.json`:

   ```json
   [{ "label": "Aspire", "adapter": "Aspire" }]
   ```

3. Open an Aspire solution and press F5, then pick "Aspire".

The AppHost is found automatically. If the workspace has several, set `appHost` to its `.csproj` (or folder), relative to the workspace. `launchProfile` picks the AppHost launch profile (default: the first one):

```json
[{ "label": "Aspire", "adapter": "Aspire", "appHost": "src/MyApp.AppHost" }]
```

Single-file AppHosts (`apphost.cs`) are not supported yet. New-style AppHosts (`Microsoft.NET.Sdk` plus the `Aspire.Hosting.AppHost` package, which Aspire 17 recommends) are detected, but not yet verified end to end.

## Known limitations

- Project sessions are labeled "(child)" in Zed. The proper fix is in Zed.
- Stopping the only project session also stops the AppHost (Zed ends the parent when its last child ends). This includes Stop or Restart of the last running project from the Aspire dashboard: the whole run ends, and Restart can't bring it back.
- Every project is debugged, even if Aspire asks for `NoDebug`.
- A sudden power loss or OS crash leaves stopped containers behind. Aspire uses fresh names per run, so they don't block the next run.

## Development

Install the extension from this folder with `zed: install dev extension` (needs Rust with the `wasm32-wasip2` target).

To use a local helper instead of the downloaded one, build it (`dotnet build helper/AspireDebugHelper`) and point Zed at its `.dll` in `settings.json`. The extension runs it with `dotnet`:

```json
{ "dap": { "Aspire": { "binary": "/path/to/aspire/helper/AspireDebugHelper/bin/Debug/net10.0/AspireDebugHelper.dll" } } }
```

Tests:

```sh
dotnet test helper/AspireDebugHelper.Tests --filter "Category!=Process"   # what CI runs
cargo build --release --target wasm32-wasip2
```

End-to-end (real helper, AppHost and netcoredbg, with a fake Zed):

```sh
tests/e2e/run.sh <scenario> <appHost csproj, relative to the repo root>
```

Scenarios: `normal`, `crash`, `apphost-exits`, `launch-error`, `debugger-exits`. Example: `tests/e2e/run.sh normal sample/Sample.AppHost/Sample.AppHost.csproj`. Docker must be running, and the scenarios use the sample's fixed ports, so stop any other AppHost first. The e2e tests expect netcoredbg in `tools/netcoredbg`.

CI runs the unit tests and the wasm build only (GitHub's macOS runners have no Docker).

## Releasing

The extension and the helper share one version (`Cargo.toml`, `extension.toml`). Pushing a tag `v<version>` builds the helper (a framework-dependent `AspireDebugHelper.dll`) and attaches `aspire-debug-helper-osx-arm64.zip` to a GitHub release; the extension downloads it from there and runs it with `dotnet`.

## License

MIT
