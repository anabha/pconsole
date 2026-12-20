# Play Console Native build

## Requirements

- Windows 10 version 1809 (build 17763) or later
- .NET SDK 10.0.401
- Visual Studio 2022 with the **.NET desktop development** workload and Windows 10/11 SDK 10.0.22621 or later
- Internet access for the first NuGet restore

The repository includes `global.json`, which selects the required .NET SDK version.

## Build from the command line

From the repository root:

```powershell
dotnet restore .\PlayConsoleNative.sln
dotnet build .\PlayConsoleNative.sln --configuration Debug -p:Platform=x64
```

To build another supported architecture, use `x86` or `ARM64` instead of `x64`:

```powershell
dotnet build .\PlayConsoleNative\PlayConsoleNative.csproj --configuration Release -p:Platform=ARM64
```

Build output is written below:

```text
PlayConsoleNative\bin\<platform>\<configuration>\net10.0-windows10.0.22621.0\<runtime>
```

## Build in Visual Studio

1. Open `PlayConsoleNative.sln`.
2. Allow NuGet restore to finish.
3. Select `Debug` or `Release` and `x64`, `x86`, or `ARM64` in the toolbar.
4. Select **Build > Build Solution**.

The installer configuration targets the x64 publish output. To prepare it, run:

```powershell
dotnet publish .\PlayConsoleNative\PlayConsoleNative.csproj --configuration Release -p:Platform=x64 -r win-x64 --self-contained true
```
