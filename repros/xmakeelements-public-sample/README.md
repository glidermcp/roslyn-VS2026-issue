# Public XMakeElements Repro Sample

This folder contains a minimal public old-style .NET Framework project that reproduces a Roslyn `MSBuildWorkspace` failure on this machine after Visual Studio 2026 installation.

## Sample

- Project: `Public.Legacy.Eval.csproj`
- Shape: old-style MSBuild project (`ToolsVersion="Current"`), targets `.NET Framework v4.8`, imports `Microsoft.Common.props` and `Microsoft.CSharp.targets`
- No customer code
- No `PackageReference`
- No project references
- No TypeScript imports

## Repro command

Run the standalone Roslyn repro utility against this sample:

```powershell
Set-Location C:\Code\glider\artifacts\repros\roslyn-msbuildworkspace-repro
dotnet run -- C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj
```

Observed result on this machine:

- Roslyn reports preferred host `NetFramework`
- `MSBuildWorkspace.OpenProjectAsync(...)` fails with `Microsoft.CodeAnalysis.MSBuild.RemoteInvocationException`
- Inner remote error text: `System.TypeInitializationException: The type initializer for 'Microsoft.Build.Shared.XMakeElements' threw an exception.`

## Control experiments

The same sample succeeds outside Roslyn's net472 build host:

```powershell
dotnet msbuild C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj /nologo /t:Restore

"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" \
  C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj /nologo /t:Restore

Set-Location C:\Code\glider
dotnet run --project .\artifacts\repros\msbuild-locator-net472\msbuild-locator-net472.csproj -- \
  "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin" \
  "C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj"
```

Observed results:

- `dotnet msbuild /t:Restore` succeeds
- VS2026 `MSBuild.exe /t:Restore` succeeds
- standalone net472 `Microsoft.Build.Locator` repro succeeds
- explicit `XMakeElements` initialization succeeds in the standalone locator repro

## Interpretation

This currently points to a Roslyn net472 build-host hosting/binding-context problem rather than a general MSBuild 18.4 regression.