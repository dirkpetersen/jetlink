$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$refs = '/nologo', '/r:System.Web.Extensions.dll', '/r:System.Security.dll'
$bad = @()
function Say($what, $ok) { "$(if ($ok) {'ok   '} else {'FAIL '}) $what"; if (-not $ok) { $script:bad += $what } }
cmd /c windows\tray\build.cmd | Out-Null
$src = [IO.File]::ReadAllText("$pwd\windows\tray\JetlinkTray.cs")

# Broken on purpose, the tests must fail
$mutants = [ordered]@{
  'the date in the tooltip' = 'Regex.Replace(Line, @" \([A-Za-z]+ \d{1,2}, \d{4}\)", "")', 'Line'
}
$tests = [IO.File]::ReadAllText("$pwd\windows\tray\Tests.cs") -replace 'new Action\[\] \{ Colours.*?App \}', 'new Action[] { Names }'
[IO.File]::WriteAllText("$pwd\only.cs", $tests)
foreach ($m in @('none') + @($mutants.Keys)) {
  $text = $src
  if ($m -ne 'none') {
    $from, $to = $mutants[$m]
    if (($src.Split([string[]]@($from), 'None')).Count -ne 2) { throw "mutant $m" }
    $text = $src.Replace($from, $to)
  }
  [IO.File]::WriteAllText("$pwd\mutant.cs", $text)
  & $csc @refs /target:exe /main:Tests /out:mutant.exe only.cs mutant.cs
  if ($LASTEXITCODE) { throw 'csc' }
  $out = & .\mutant.exe windows\tray\out\try-with-fake-server
  $code = $LASTEXITCODE
  $out | Select-String 'FAIL|passed,'
  Say "tests with: $m" (($code -eq 0) -eq ($m -eq 'none'))
}

# update.cmd, with an old app that differs by one byte at the end
$new = 'up date\Jetlink-new'; $app = 'up date\Jetlink\Jetlink'
New-Item -ItemType Directory -Force $new, "$app\bin" | Out-Null
Copy-Item windows\tray\out\JetlinkTray.exe, .github\check\update.cmd $new
Set-Content "$new\VERSION" 'new'; Set-Content "$app\VERSION" 'old'
function Update { $p = Start-Process cmd -ArgumentList "/c `"`"$pwd\$new\update.cmd`" < nul > `"$pwd\update.txt`" 2>&1`"" -PassThru -WindowStyle Hidden; if (-not $p.WaitForExit(30000)) { throw 'update.cmd hangs' }; $script:code = $p.ExitCode; Get-Content update.txt | Out-Host }
function Hash($f) { (Get-FileHash $f).Hash }
Update; Say 'no app folder: refused' ($code -eq 1)
Copy-Item windows\tray\out\try-with-fake-server\jetlink-server.exe "$app\bin"
$bytes = [IO.File]::ReadAllBytes("$pwd\windows\tray\out\JetlinkTray.exe") + [byte]0
[IO.File]::WriteAllBytes("$pwd\$app\bin\JetlinkTray.exe", $bytes)
Set-Content "$app\start.cmd" "@echo off`r`nset `"LOCALAPPDATA=%~dp0data`"`r`nstart `"`" `"%~dp0bin\JetlinkTray.exe`""
$old = Hash "$app\bin\JetlinkTray.exe"; $want = Hash "$new\JetlinkTray.exe"
$p = Start-Process "$app\bin\JetlinkTray.exe" -PassThru; Start-Sleep 4
Say 'the old app runs' (-not $p.HasExited)
Update; Say 'running: refused, nothing changed' ($code -eq 1 -and (Hash "$app\bin\JetlinkTray.exe") -eq $old -and (Get-ChildItem "$app\bin").Count -eq 2 -and (Get-Content "$app\VERSION") -eq 'old')
Stop-Process $p; Start-Sleep 2
Update; Start-Sleep 4
$run = @(Get-Process JetlinkTray -ErrorAction SilentlyContinue)
Say 'installed, the old one kept, no leftover, started' ($code -eq 0 -and (Hash "$app\bin\JetlinkTray.exe") -eq $want -and (Hash "$app\bin\JetlinkTray.old.exe") -eq $old -and (Get-ChildItem "$app\bin").Count -eq 3 -and (Get-Content "$app\VERSION") -eq 'new' -and $run.Count -eq 1 -and (Test-Path "$app\data\Jetlink\tray.log"))
$run | Stop-Process; Start-Sleep 2
Update; Start-Sleep 2; Say 'twice: the old one is still the old one' ($code -eq 0 -and (Hash "$app\bin\JetlinkTray.old.exe") -eq $old)
Get-Process JetlinkTray -ErrorAction SilentlyContinue | Stop-Process
if ($bad) { throw "wrong: $($bad -join '; ')" }
