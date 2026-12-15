param(
    [Parameter(Mandatory)]
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string] $Rid,
    [switch] $RidOnly
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
[xml] $props = Get-Content -Raw -LiteralPath "$root/Directory.Build.props"
$version = [string] $props.Project.PropertyGroup.Version
$feed = "$root/artifacts/packages"
if ($RidOnly) { $feed = "$feed-$Rid" }
$feed = (Resolve-Path -LiteralPath $feed).Path
# Outside the repo so Directory.Build.props and source project targets cannot affect the consumer.
$work = Join-Path ([IO.Path]::GetTempPath()) "gpui-consumer-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
$source = [Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$source" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="GPUI.NET*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content "$work/NuGet.Config" -Encoding utf8

function Test-GpuiConsumer {
    param([string] $Name, [string[]] $Runtime = @(), [string] $ExpectedError, [switch] $Library, [string] $TargetRid = $Rid)
    $dir = Join-Path $work $Name
    New-Item -ItemType Directory -Path $dir | Out-Null
    $project = "$dir/Consumer.csproj"
    $type = if ($Library) { 'Library' } else { 'Exe' }
    $portable = $Name -in 'GPUI.NET.Runtime', 'GPUI.NET.Runtime.Fast'
    $target = if (!$portable) { "<RuntimeIdentifier>$TargetRid</RuntimeIdentifier>" }
    $refs = foreach ($id in @('GPUI.NET') + $Runtime) {
        "<PackageReference Include=""$id"" Version=""[$version]"" />"
    }
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>$type</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    $target
    <SelfContained>false</SelfContained>
  </PropertyGroup>
  <ItemGroup>$($refs -join "`n")</ItemGroup>
</Project>
"@ | Set-Content $project -Encoding utf8
    @'
using Gpui;
using Gpui.Interop;

[GpuiView]
internal sealed partial class Root : View
{
    protected override Element Render(ref RenderContext ui) => ui.Text("GPUI.NET");
    public static void Main()
    {
        _ = Root.Spec();
        _ = NativeRuntime.Load();
        System.Console.WriteLine("Loaded native host");
    }
}
'@ | Set-Content "$dir/Program.cs" -Encoding utf8

    $PSNativeCommandUseErrorActionPreference = $false
    dotnet restore $project --configfile "$work/NuGet.Config" --packages "$work/cache" -v:q
    if ($LASTEXITCODE) { throw "$Name restore failed" }
    $output = & dotnet publish $project --no-restore -o "$dir/out" -v:q 2>&1
    if ($ExpectedError) {
        if (!$LASTEXITCODE -or !($output -match $ExpectedError)) {
            throw "Expected $ExpectedError for $Name. $output"
        }
        Write-Host "$Name rejected with $ExpectedError"
        return
    }
    if ($LASTEXITCODE) { throw "$Name publish failed. $output" }
    if ($IsWindows -and !$Library) {
        $manifest = dotnet msbuild $project -getProperty:ApplicationManifest
        if ($LASTEXITCODE -or $manifest -notlike '*GPUI.NET.Windows.manifest') {
            throw "Missing default Windows application manifest for $Name"
        }
    }
    $assets = Get-Content "$dir/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
    $resolved = @($assets.libraries.Keys | Where-Object { $_ -match '^GPUI\.NET\.Runtime[./]' } |
        ForEach-Object { $_.Split('/')[0] })
    if ($Library) {
        if ($resolved.Count) { throw "Managed library pulled in $resolved" }
        return
    }
    $id = $Runtime[0]
    $leaf = if ($id.EndsWith(".$Rid")) { $id } else { "$id.$Rid" }
    $expected = if ($id -eq $leaf) { @($leaf) } else { @($id, "$id.win-x64", "$id.linux-x64", "$id.osx-arm64") }
    if (($resolved | Sort-Object) -join ',' -ne (($expected | Sort-Object) -join ',')) {
        throw "$Name resolved unexpected runtimes: $resolved"
    }
    $native = Get-ChildItem "$work/cache/$($leaf.ToLowerInvariant())/$version/runtimes/$Rid/native" -File
    $published = if ($portable) { "$dir/out/runtimes/$Rid/native" } else { "$dir/out" }
    if ($native.Count -ne 1 -or (Get-FileHash $native.FullName).Hash -ne (Get-FileHash "$published/$($native.Name)").Hash) {
        throw "$Name published a different native binary"
    }
    $exe = if ($IsWindows) { 'Consumer.exe' } else { 'Consumer' }
    & "$dir/out/$exe"
    if ($LASTEXITCODE) { throw "$Name native load failed" }
    Write-Host "$Name verified $leaf"
}

try {
    foreach ($id in 'GPUI.NET.Runtime', 'GPUI.NET.Runtime.Fast') {
        Test-GpuiConsumer -Name "$id.$Rid" -Runtime "$id.$Rid"
        if (!$RidOnly) {
            Test-GpuiConsumer -Name $id -Runtime $id
            Test-GpuiConsumer -Name "$id.Targeted" -Runtime $id
        }
    }
    Test-GpuiConsumer -Name Missing -ExpectedError GPUIRT001
    $otherRid = if ($Rid -eq 'win-x64') { 'linux-x64' } else { 'win-x64' }
    Test-GpuiConsumer -Name Mismatch -Runtime "GPUI.NET.Runtime.$Rid" -TargetRid $otherRid -ExpectedError GPUIRT003
    Test-GpuiConsumer -Name Mixed -Runtime "GPUI.NET.Runtime.$Rid","GPUI.NET.Runtime.Fast.$Rid" -ExpectedError GPUIRT002
    if (!$RidOnly) {
        Test-GpuiConsumer -Name MixedAggregates -Runtime 'GPUI.NET.Runtime','GPUI.NET.Runtime.Fast' -ExpectedError GPUIRT002
    }
    Test-GpuiConsumer -Name Shared -Library
} finally {
    if ((Resolve-Path -LiteralPath $work).Path -eq [IO.Path]::GetFullPath($work)) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
