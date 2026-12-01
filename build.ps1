param(
    [string]$RhinoSystemDir = "C:\Program Files\Rhino 8\System",
    [string]$OutDir = "$PSScriptRoot\bin\Release"
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path "$RhinoSystemDir\RhinoCommon.dll")) {
    throw "RhinoCommon.dll not found in '$RhinoSystemDir'. Please pass -RhinoSystemDir pointing to Rhino 8\System."
}

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$outRhp = Join-Path $OutDir "RhinoCraft.rhp"
$outPdb = Join-Path $OutDir "RhinoCraft.pdb"

# Load Roslyn compiler assemblies shipped with Rhino 8
$roslynDeps = @(
    "System.Runtime.CompilerServices.Unsafe.dll",
    "System.Memory.dll",
    "System.Buffers.dll",
    "System.Numerics.Vectors.dll",
    "System.Collections.Immutable.dll",
    "System.Reflection.Metadata.dll",
    "System.Text.Encoding.CodePages.dll",
    "Microsoft.CodeAnalysis.dll",
    "Microsoft.CodeAnalysis.CSharp.dll"
)

# Register assembly resolver for Rhino 8 System folder so Roslyn finds exact versions
$script:inResolve = $false
$resolver = [System.ResolveEventHandler]{
    param($s, $e)
    if ($script:inResolve) { return $null }
    $script:inResolve = $true
    try {
        $shortName = ($e.Name -split ',')[0]
        if ($shortName.EndsWith(".resources")) { return $null }
        $candidate = Join-Path $RhinoSystemDir ($shortName + ".dll")
        if (Test-Path $candidate) {
            return [System.Reflection.Assembly]::LoadFrom($candidate)
        }
        return $null
    }
    finally {
        $script:inResolve = $false
    }
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)

foreach ($dll in $roslynDeps) {
    $p = Join-Path $RhinoSystemDir $dll
    if (Test-Path $p) { [void][System.Reflection.Assembly]::LoadFrom($p) }
}

# Parse all C# source files under src/
$parseOpts = [Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::new([Microsoft.CodeAnalysis.CSharp.LanguageVersion]::Latest)
$srcFiles = Get-ChildItem -Path (Join-Path $PSScriptRoot "src") -Recurse -Filter "*.cs"
Write-Host "Compiling $($srcFiles.Count) source files with Roslyn..." -ForegroundColor Cyan

$trees = New-Object 'System.Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]'
foreach ($f in $srcFiles) {
    $code = [System.IO.File]::ReadAllText($f.FullName, [System.Text.Encoding]::UTF8)
    $tree = [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText($code, $parseOpts, $f.FullName, [System.Text.Encoding]::UTF8)
    $trees.Add($tree)
}

# Reference .NET Framework 4.8 BCL + Rhino 8 SDK (RhinoCommon, Rhino.UI, Eto)
$fxDir = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$refPaths = @(
    "$fxDir\mscorlib.dll",
    "$fxDir\netstandard.dll",
    "$fxDir\System.dll",
    "$fxDir\System.Core.dll",
    "$fxDir\System.Drawing.dll",
    "$fxDir\System.Windows.Forms.dll",
    "$fxDir\System.Numerics.dll",
    "$fxDir\System.Xml.dll",
    "$fxDir\Microsoft.CSharp.dll",
    "$fxDir\Facades\System.Runtime.dll",
    "$RhinoSystemDir\RhinoCommon.dll",
    "$RhinoSystemDir\Rhino.UI.dll",
    "$RhinoSystemDir\Eto.dll"
)

$refs = New-Object 'System.Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]'
foreach ($rp in $refPaths) {
    if (Test-Path $rp) {
        $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($rp))
    }
}

$compOpts = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new(
    [Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary
).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release
).WithPlatform([Microsoft.CodeAnalysis.Platform]::AnyCpu)

$compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create(
    "RhinoCraft",
    $trees,
    $refs,
    $compOpts
)

$peStream = New-Object System.IO.MemoryStream
$pdbStream = New-Object System.IO.MemoryStream
$emitOpts = [Microsoft.CodeAnalysis.Emit.EmitOptions]::new($false, [Microsoft.CodeAnalysis.Emit.DebugInformationFormat]::PortablePdb)
$result = $compilation.Emit($peStream, $pdbStream, $null, $null, $null, $emitOpts)

foreach ($diag in $result.Diagnostics) {
    if ($diag.Severity -eq [Microsoft.CodeAnalysis.DiagnosticSeverity]::Error) {
        Write-Host $diag.ToString() -ForegroundColor Red
    }
    elseif ($diag.Severity -eq [Microsoft.CodeAnalysis.DiagnosticSeverity]::Warning) {
        Write-Host $diag.ToString() -ForegroundColor Yellow
    }
}

if (-not $result.Success) {
    throw "Build failed with compiler errors."
}

# Clean up any previous unlocked .old backup files
Get-ChildItem $OutDir -Filter "RhinoCraft.old*" -ErrorAction SilentlyContinue | ForEach-Object {
    try { Remove-Item $_.FullName -Force -ErrorAction Stop } catch { }
}

# Write new .rhp & .pdb (if currently locked by running Rhino 8, rename the loaded file on NTFS so the new .rhp writes to the exact path!)
try {
    [System.IO.File]::WriteAllBytes($outRhp, $peStream.ToArray())
    try { [System.IO.File]::WriteAllBytes($outPdb, $pdbStream.ToArray()) } catch { }
}
catch {
    $stamp = [DateTime]::Now.ToString("HHmmss")
    Move-Item -Path $outRhp -Destination (Join-Path $OutDir "RhinoCraft.old_$stamp.rhp") -Force
    if (Test-Path $outPdb) {
        try { Move-Item -Path $outPdb -Destination (Join-Path $OutDir "RhinoCraft.old_$stamp.pdb") -Force -ErrorAction SilentlyContinue } catch { }
    }
    [System.IO.File]::WriteAllBytes($outRhp, $peStream.ToArray())
    try { [System.IO.File]::WriteAllBytes($outPdb, $pdbStream.ToArray()) } catch { }
    Write-Host "Note: Rhino 8 is currently running; replaced RhinoCraft.rhp in-place (restart Rhino 8 to load the new build)." -ForegroundColor Yellow
}
finally {
    $peStream.Dispose()
    $pdbStream.Dispose()
}

$info = Get-Item $outRhp
Write-Host "SUCCESS! Built Rhino 8 plug-in: $($info.FullName) ($([Math]::Round($info.Length / 1KB, 1)) KB)" -ForegroundColor Green
