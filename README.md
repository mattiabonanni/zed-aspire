# Aspire for Zed

Debug .NET Aspire apps in Zed. One F5 runs the AppHost and debugs every project it starts, with breakpoints in startup code working. The Aspire dashboard opens in your browser, already logged in. Stopping the session stops the projects, the AppHost and Aspire's containers.

## How it works

```mermaid
flowchart LR
    subgraph zed["Zed"]
        ext["Aspire extension<br/>(Rust, WASM)"]
        panel["Debug panel<br/>Aspire session +<br/>one child per project"]
    end

    helper["AspireDebugHelper<br/>(debug adapter, C#)"]
    apphost["AppHost"]
    dcp["Aspire orchestrator<br/>(DCP)"]
    containers[("Containers<br/>SQL, Redis, RabbitMQ…")]
    ncdbg["netcoredbg<br/>(one per project)"]
    project["Your project<br/>under the debugger"]

    ext -->|"downloads and starts"| helper
    panel <-->|"Debug Adapter Protocol (TCP)"| helper
    helper -->|"builds and starts,<br/>with DEBUG_SESSION_* set"| apphost
    apphost --> dcp
    dcp -->|"runs as usual"| containers
    dcp -->|"IDE execution protocol:<br/>launch project X"| helper
    helper -->|"relays each child session"| ncdbg
    ncdbg -->|"launches"| project
```

### Why there is a helper (the debug adapter)

When an IDE debugs an Aspire app, Aspire doesn't start your projects itself. Its orchestrator (DCP) asks the IDE to launch each one over Aspire's *IDE execution* protocol (HTTP and a WebSocket), so the IDE can start it under its debugger from the first line. Containers and other resources keep running the normal way. Visual Studio, VS Code and Rider all work like this.

Zed doesn't speak that protocol, and a Zed extension can't either: it runs sandboxed as WebAssembly and can't listen on a port. So the extension only downloads and starts a small native program, the helper, which Zed sees as a debug adapter. The helper sits between three parties:

- **To Zed** it is the debug adapter for the "Aspire" session. For each project it asks Zed to open a child session (the DAP `startDebugging` request), which connects back to the same helper.
- **To Aspire** it is the "IDE": it serves the endpoint DCP calls to launch, stop and report on projects.
- **To netcoredbg** it is the client: it starts one netcoredbg per project and relays that child session's messages, swapping in the real launch arguments Aspire asked for (assembly, environment, arguments, working folder).

Attaching a debugger to processes that `aspire run` already started would need no helper, but it can't catch startup code and has to be done by hand for every project.

### What happens on F5

1. The extension starts the helper on a free port and Zed connects to it.
2. The helper finds the AppHost, builds it, and starts it with `DEBUG_SESSION_*` variables pointing at its own endpoint.
3. DCP starts the containers and, for each project, asks the helper to launch it.
4. The helper asks Zed to open a child session; netcoredbg launches the project, so breakpoints in startup code hit.
5. When the AppHost prints its dashboard login link, the helper opens it in your browser.

### What happens on Stop

Zed stops the project sessions, then asks the helper to terminate. The helper shuts the AppHost down gracefully (SIGTERM) before answering, and DCP removes the containers. If Zed crashes instead, the AppHost notices the helper is gone (it watches the helper's process, the same way `aspire run` works) and shuts itself down.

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
