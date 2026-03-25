# Roslyn Issue Draft: net472 BuildHost fails with XMakeElements after VS2026 selection

## Title

`MSBuildWorkspace` net472 BuildHost fails with `TypeInitializationException` for `Microsoft.Build.Shared.XMakeElements` after selecting VS2026 MSBuild, while direct `MSBuild.exe` and standalone `Microsoft.Build.Locator` evaluation succeed

## Summary

We are seeing a failure when `Microsoft.CodeAnalysis.Workspaces.MSBuild` opens an old-style .NET Framework project on Windows after Visual Studio 2026 is installed.

Roslyn selects the `NetFramework` build host for the project, and that build host registers the VS2026 MSBuild instance. `MSBuildWorkspace.OpenProjectAsync(...)` then fails with a remote exception whose payload is:

`System.TypeInitializationException: The type initializer for 'Microsoft.Build.Shared.XMakeElements' threw an exception.`

The same project shape succeeds when evaluated directly via:

- `dotnet msbuild /t:Restore`
- VS2026 `MSBuild.exe /t:Restore`
- a standalone `net472` repro using `Microsoft.Build.Locator` plus direct `Microsoft.Build` evaluation

That makes this look more like a Roslyn net472 build-host hosting/binding-context problem than a raw MSBuild regression.

## Environment

- OS: Windows 11 Insider / build `10.0.26200`
- .NET SDK: `10.0.201`
- .NET runtime: `10.0.5`
- Roslyn package: `Microsoft.CodeAnalysis.Workspaces.MSBuild 5.3.0`
- C# workspace package: `Microsoft.CodeAnalysis.CSharp.Workspaces 5.3.0`
- Microsoft.Build.Locator: `1.11.2`
- Visual Studio 2026 Community: `18.4.2`
- Registered MSBuild in failing net472 host: `18.4.11620.152` from `C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin`

## Public repro sample

A minimal public sample is attached in this repo:

- `artifacts/repros/xmakeelements-public-sample/Public.Legacy.Eval.csproj`

This is an old-style project that targets `.NET Framework v4.8`, imports `Microsoft.Common.props` and `Microsoft.CSharp.targets`, and contains a single `Class1.cs` file.

## Repro utility

A standalone Roslyn repro utility is attached in this repo:

- `artifacts/repros/roslyn-msbuildworkspace-repro/roslyn-msbuildworkspace-repro.csproj`
- `artifacts/repros/roslyn-msbuildworkspace-repro/Program.cs`

It does not use our production Glider code. It directly:

1. registers MSBuild with `MSBuildLocator.RegisterDefaults()`
2. prints the preferred Roslyn build host kind via reflection (`NetFramework` for this sample)
3. calls `MSBuildWorkspace.OpenProjectAsync(...)`
4. prints the exception chain and workspace failures

## Repro steps

```powershell
Set-Location C:\Code\glider\artifacts\repros\roslyn-msbuildworkspace-repro
dotnet run -- C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj
```

## Actual result

Relevant output:

```text
MSBuildLocator: RegisterDefaults -> .NET Core SDK 10.0.201 @ C:\Program Files\dotnet\sdk\10.0.201
Preferred host for original project: NetFramework
RESULT: failure
[0] Microsoft.CodeAnalysis.MSBuild.RemoteInvocationException: An exception of type System.TypeInitializationException was thrown: The type initializer for 'Microsoft.Build.Shared.XMakeElements' threw an exception.
```

Roslyn also reports workspace failures during build-host shutdown, including that the `BuildHost` process is not responding.

## Expected result

`MSBuildWorkspace.OpenProjectAsync(...)` should succeed for the attached sample, or at minimum surface the true underlying cause from the build host if the project is invalid.

## Controls that succeed

These all succeed on the same machine with the same VS2026 MSBuild installation:

```powershell
dotnet msbuild C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj /nologo /t:Restore

"C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe" \
  C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj /nologo /t:Restore

Set-Location C:\Code\glider
dotnet run --project .\artifacts\repros\msbuild-locator-net472\msbuild-locator-net472.csproj -- \
  "C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin" \
  "C:\Code\glider\artifacts\repros\xmakeelements-public-sample\Public.Legacy.Eval.csproj"
```

Standalone locator repro success output includes:

```text
MSBuildLocator registration: success
XMakeElements initialization: success
Project evaluation returned instance type: Microsoft.Build.Evaluation.Project
Roslyn-style project evaluation returned instance type: Microsoft.Build.Evaluation.Project
RESULT: success
```

## Additional observations

- On the original customer project, we were able to remove project references, TypeScript imports/packages, and service items without changing the failure signature.
- A skeletonized variant of that project still failed the same way.
- The attached public sample also fails the same way, which suggests the problem can be reproduced without customer code.
- The failing behavior appears only in Roslyn's `NetFramework` build host path. The `NetCore` build host remains healthy on this machine.

## Why this looks like Roslyn rather than MSBuild

The same MSBuild 18.4 bits work when invoked directly and when hosted by a standalone `net472` program using `Microsoft.Build.Locator`. The failure appears only when those bits are loaded inside Roslyn's net472 build-host executable path.

That suggests the likely fix area is one of:

- build-host assembly binding / probing context
- build-host process startup / registration environment
- Roslyn's net472 host packaging assumptions against VS2026 MSBuild layout
- an interaction between Roslyn's build-host loading path and MSBuild static initialization that is not present in direct-host scenarios

If the Roslyn investigation proves that `XMakeElements` itself is exposing a latent hostability bug, we can retarget the issue, but based on the current controls this does not look like a raw `MSBuild.exe` regression.