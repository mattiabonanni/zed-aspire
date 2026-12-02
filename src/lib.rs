use std::path::PathBuf;
use zed_extension_api::{
    self as zed, serde_json, Architecture, DebugAdapterBinary, DebugTaskDefinition,
    DownloadedFileType, Os, StartDebuggingRequestArguments, StartDebuggingRequestArgumentsRequest,
    TcpArgumentsTemplate, Worktree,
};

const NETCOREDBG_VERSION: &str = "3.2.0-1092";

struct Aspire;

/// Downloads `url` as a zip into `dir` unless `file` (relative to the work dir) already exists.
fn ensure_downloaded(url: &str, dir: &str, file: &str) -> Result<(), String> {
    if std::fs::metadata(file).is_ok() {
        return Ok(());
    }
    zed::download_file(url, dir, DownloadedFileType::Zip)
        .map_err(|e| format!("failed to download {url}: {e}"))
}

fn absolute(path: &str) -> Result<String, String> {
    let cwd = std::env::current_dir().map_err(|e| e.to_string())?;
    Ok(cwd.join(PathBuf::from(path)).to_string_lossy().into_owned())
}

impl zed::Extension for Aspire {
    fn new() -> Self {
        Aspire
    }

    fn get_dap_binary(
        &mut self,
        _adapter_name: String,
        config: DebugTaskDefinition,
        user_provided_debug_adapter_path: Option<String>,
        worktree: &Worktree,
    ) -> Result<DebugAdapterBinary, String> {
        if zed::current_platform() != (Os::Mac, Architecture::Aarch64) {
            return Err("The Aspire debugger currently supports macOS on Apple Silicon only.".into());
        }
        // The helper is a framework-dependent AspireDebugHelper.dll, run with the user's own dotnet: that finds the
        // .NET runtime wherever it is installed (an apphost would only look in DOTNET_ROOT and the default location).
        let dotnet = worktree.which("dotnet").ok_or(
            "dotnet was not found on PATH. Install the .NET SDK or start Zed from a shell where dotnet is available.",
        )?;

        let helper_dll = match user_provided_debug_adapter_path {
            Some(path) => path,
            None => {
                let version = env!("CARGO_PKG_VERSION");
                let dir = format!("aspire-debug-helper-{version}");
                let dll = format!("{dir}/AspireDebugHelper.dll");
                ensure_downloaded(
                    &format!("https://github.com/mattiabonanni/zed-aspire/releases/download/v{version}/aspire-debug-helper-osx-arm64.zip"),
                    &dir,
                    &dll,
                )?;
                absolute(&dll)?
            }
        };

        let dir = format!("netcoredbg-{NETCOREDBG_VERSION}");
        let binary = format!("{dir}/netcoredbg/netcoredbg");
        ensure_downloaded(
            &format!("https://github.com/Samsung/netcoredbg/releases/download/{NETCOREDBG_VERSION}/netcoredbg-osx-arm64.zip"),
            &dir,
            &binary,
        )?;
        zed::make_file_executable(&binary)
            .map_err(|e| format!("failed to make {binary} executable: {e}"))?;
        let netcoredbg = absolute(&binary)?;

        let tcp = zed::resolve_tcp_template(TcpArgumentsTemplate { host: None, port: None, timeout: None })?;
        Ok(DebugAdapterBinary {
            command: Some(dotnet),
            arguments: vec![
                helper_dll,
                "--port".into(),
                tcp.port.to_string(),
                "--netcoredbg".into(),
                netcoredbg,
                "--workspace".into(),
                worktree.root_path(),
            ],
            envs: worktree.shell_env(),
            cwd: None,
            connection: Some(tcp),
            request_args: StartDebuggingRequestArguments {
                configuration: config.config,
                request: StartDebuggingRequestArgumentsRequest::Launch,
            },
        })
    }

    fn dap_request_kind(
        &mut self,
        _adapter_name: String,
        _config: serde_json::Value,
    ) -> Result<StartDebuggingRequestArgumentsRequest, String> {
        Ok(StartDebuggingRequestArgumentsRequest::Launch)
    }
}

zed::register_extension!(Aspire);
