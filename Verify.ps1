# Requires PowerShell 7. Check the index itself, not only the working copy.
param([switch]$Binary)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$expected = @(
    '.gitattributes','.gitignore','.github/workflows/build.yml',
    'Build.ps1','Verify.ps1','README.md','LICENSE','docs/SignPath.md',
    'sample/Example.vrcsetup','tests/Tests.cs','src/Distribution.cs','src/Project.cs',
    'src/SetupEngine.cs','src/SetupWindow.cs','src/Shell.xaml','src/Start.xaml',
    'src/StartWindow.cs','src/app.manifest'
)
function Test-PublicContent([string]$Label,[string]$Data) {
    $patterns = @(
      '(?i)gh[pousr]_[a-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,}',
      '-----BEGIN [A-Z ]*PRIVATE KEY-----',
      '(?i)https?://[^/\s]+:[^/\s]+@',
      '(?i)\b[A-Z]:[\\/]Users[\\/](?!Member\b)[^\\/\s]+',
      '(?i)git@github\.com:[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+',
      '(?i)https://github\.com/(?!natane-abura/VRCProjectSetup(?:\b|$)|settings/(?:profile|ssh/new|keys)(?![a-z0-9_./-]))[a-z0-9_.-]+/[a-z0-9_.-]+',
      '(?i)https://(?:raw\.githubusercontent\.com|api\.github\.com/repos)/',
      '(?i)"(?:owner|repository)"\s*:\s*"(?!example"|SampleWorld")[^"]+'
    )
    foreach ($pattern in $patterns) {
        if ($Data -match $pattern) { throw "Private data pattern in $Label. Review locally." }
    }
}
Push-Location $PSScriptRoot
try {
    $paths = @(git ls-files --cached)
    if ($LASTEXITCODE -or (Compare-Object -CaseSensitive ($expected | Sort-Object) ($paths | Sort-Object))) {
        throw 'Unexpected tracked path or missing file. Check git status locally.'
    }
    git diff --quiet --
    if ($LASTEXITCODE) { throw 'Unstaged changes. Review and stage the intended public files first.' }
    foreach ($file in $expected) {
        $info = git ls-files --stage -- $file
        if ($LASTEXITCODE -or $info -notmatch '^100644 [a-z0-9]+ 0\s') { throw "Unexpected Git mode in $file" }
        $stream = [IO.MemoryStream]::new()
        try {
            $p = [Diagnostics.ProcessStartInfo]::new('git')
            $p.WorkingDirectory = $PSScriptRoot
            $p.UseShellExecute = $false
            $p.RedirectStandardOutput = $true
            $p.ArgumentList.Add('show')
            $p.ArgumentList.Add(":$file")
            $proc = [Diagnostics.Process]::Start($p)
            $proc.StandardOutput.BaseStream.CopyTo($stream)
            $proc.WaitForExit()
            if ($proc.ExitCode -or $stream.Length -gt 131072) { throw "Bad source file $file" }
            $bytes = $stream.ToArray()
            if ($bytes -contains 0) { throw "Binary data in $file" }
            $value = [Text.UTF8Encoding]::new($false,$true).GetString($bytes)
            Test-PublicContent $file $value
            if ($file -eq 'sample/Example.vrcsetup' -and
                [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -cne 'AAF4A54635B0C3EDB9A8B4D3FFA5B900289F03800D3AF5E571AB98AFD6173362') {
                throw 'Only the reviewed demo configuration may be published.'
            }
        } finally { $stream.Dispose() }
    }
    Write-Host "Checked $($paths.Count) public source paths."
    if ($Binary) {
        $path = Join-Path $PSScriptRoot 'out/VRCProjectSetup.exe'
        $data = [IO.File]::ReadAllBytes($path)
        Test-PublicContent 'exe' ([Text.Encoding]::UTF8.GetString($data))
        foreach ($offset in 0,1) {
            Test-PublicContent 'exe' ([Text.Encoding]::Unicode.GetString($data,$offset,$data.Length-$offset))
        }
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
        if ($info.ProductName -cne 'VRCProjectSetup' -or $info.ProductVersion -cne $info.FileVersion) {
            throw 'Unexpected executable metadata.'
        }
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
        if ((Get-Content -LiteralPath "$path.sha256" -Raw).Trim() -cne "$hash  VRCProjectSetup.exe") {
            throw 'Executable hash mismatch.'
        }
        Write-Host "Verified VRCProjectSetup $($info.FileVersion) SHA256 $hash"
    }
} finally { Pop-Location }
