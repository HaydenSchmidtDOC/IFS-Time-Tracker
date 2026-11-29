# CLAUDE.md

## Building and running executables (EDR / CrowdStrike safety)

CrowdStrike killed a prototype exe built here and raised a ransomware alert (ProcRansomware, Nov 2026). It flagged an unsigned exe launched from `%TEMP%` by a scripted PowerShell, which then extracted DLLs into `%LocalAppData%\Temp\.net\`. Do not repeat that pattern:

- **Never build or run executables from `%TEMP%` or the Claude scratchpad.** Put prototypes and spikes in `.claude/spikes/<name>/` inside this repo (gitignored), and build to the normal `bin/` folder.
- **No single-file or self-contained publishes** (`PublishSingleFile`, `SelfContained`, `IncludeNativeLibrariesForSelfExtract`, `EnableCompressionInSingleFile`) unless the user asks for one. These extract native DLLs to Temp on first run, which triggers the alert. Use `dotnet build` / `dotnet run` (framework-dependent) to test.
- **Don't launch freshly built exes through PowerShell with `-ExecutionPolicy Bypass`.** Prefer `dotnet run --project <path>`, or `dotnet <path>.dll`.
- **Ask before running any new, unsigned binary**, and before doing publish-variant comparisons (size, startup, memory). Say what will run and where.
- Use clear names that match the project (for example `TimeTracker.SpikeWpfUi`), not generic ones like `SpikeA.exe`.
- Clean up spike build output when the comparison is done.
