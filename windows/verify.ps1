$ErrorActionPreference = 'Stop'
$env:PYTHONUTF8 = '1'
$work = Split-Path -Parent $PSScriptRoot
$installer = (Resolve-Path -LiteralPath (Join-Path $work 'outputs/Bingliao-Desktop-Setup-x64-v2.0.3.exe')).Path
$sample = Join-Path (Join-Path $work 'outputs') ('bingliao-installer-test-' + [Guid]::NewGuid().ToString('N'))
$program = Join-Path $sample 'Bingliao'
$chatData = Join-Path $sample 'user-data'
New-Item -ItemType Directory -Path $sample | Out-Null

function Assert-Check([bool]$condition, [string]$message) {
    if (!$condition) { throw $message }
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$verifier = Join-Path $sample 'Verify.exe'
& $csc /nologo /platform:x64 ("/out:" + $verifier) (Join-Path $PSScriptRoot 'Verify.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile installer verification' }
& $verifier $installer $sample
if ($LASTEXITCODE -ne 0) { throw 'Installer verification failed' }

$python = Join-Path $program 'runtime/python.exe'
& $python -X utf8 -B -c "import pathlib, sqlite3, ssl, sys, zlib; root = pathlib.Path(sys.executable).parent; assert all(pathlib.Path(p).is_relative_to(root) for p in sys.path); assert sqlite3.connect(':memory:').execute('SELECT 1').fetchone() == (1,); print('PASS: self-contained Python, SQLite and DLL loading')"
if ($LASTEXITCODE -ne 0) { throw 'Embedded runtime failed' }
Copy-Item -LiteralPath (Join-Path $work 'verify_api.py'),(Join-Path $work 'http_fixture.py') -Destination $sample
& $python -X utf8 -B -c 'import runpy, sys; sys.path.insert(0, sys.argv[1]); runpy.run_path(sys.argv[1] + "/verify_api.py", run_name="__main__")' $sample
if ($LASTEXITCODE -ne 0) { throw 'Installed chat service failed API tests' }

$hostProcess = [Diagnostics.Process]::new()
$hostProcess.StartInfo.FileName = $python
$hostScript = Join-Path $program 'server.py'
$hostProcess.StartInfo.Arguments = "-X utf8 -B `"$hostScript`" --managed --host 127.0.0.1 --port 0 --data-dir `"$chatData`""
$hostProcess.StartInfo.UseShellExecute = $false
$hostProcess.StartInfo.CreateNoWindow = $true
$hostProcess.StartInfo.RedirectStandardInput = $true
$hostProcess.StartInfo.RedirectStandardOutput = $true
$hostProcess.StartInfo.RedirectStandardError = $true
$hostProcess.StartInfo.StandardOutputEncoding = [Text.Encoding]::UTF8
try {
    $started = $hostProcess.Start()
    $reported = $false
    for ($count = 0; $count -lt 3; $count++) {
        $line = $hostProcess.StandardOutput.ReadLineAsync()
        Assert-Check ($line.Wait(8000)) 'Server could not start within 8 seconds'
        if ($line.Result -match 'http://127\.0\.0\.1:[0-9]+') { $reported = $true; break }
    }
    if (!$reported) { throw 'Server did not print a loopback address' }
    $hostProcess.StandardInput.Close()
    Assert-Check ($hostProcess.WaitForExit(6000)) 'Server did not stop after closing the launcher pipe'
    Assert-Check ($hostProcess.ExitCode -eq 0) 'Server returned an error while stopping'
    Assert-Check (Test-Path -LiteralPath (Join-Path $chatData 'chat.sqlite3')) 'Data directory was not used'
}
finally {
    if ($started -and !$hostProcess.HasExited) { $hostProcess.Kill() }
    $hostProcess.Dispose()
}
Write-Output 'PASS: EXE resource installation, shortcut creation, reinstall/rollback without data loss, and packaged server startup and shutdown.'

$clientVerifier = Join-Path $sample 'VerifyDesktop.exe'
$clientSources = @('Shared.cs','DesktopLauncher.cs','DesktopApi.cs','DesktopDialogs.cs','DesktopWindow.cs','MarkdownBody.cs','ImageAttachment.cs','FloatingIcon.cs','DesktopSession.cs','LocalNode.cs','CliRegistration.cs','VerifyDesktop.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$desktopAssembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $program 'Tongwang.exe')))
$iconResources = foreach ($name in @('Brand.png','Floating.png','FloatingUnread.png')) {
    $path = Join-Path $sample $name
    $resource = 'Bingliao.' + $name
    $sourceIcon = $desktopAssembly.GetManifestResourceStream($resource)
    try {
        $targetIcon = [IO.File]::Create($path)
        try { $sourceIcon.CopyTo($targetIcon) } finally { $targetIcon.Dispose() }
    } finally { $sourceIcon.Dispose() }
    '/resource:' + $path + ',' + $resource
}
& $csc /nologo /platform:x64 /codepage:65001 /main:Bingliao.DesktopCheck /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Net.Http.dll /reference:System.Security.dll /reference:System.Web.Extensions.dll ("/out:" + $clientVerifier) @iconResources @clientSources
if ($LASTEXITCODE -ne 0) { throw 'Could not compile desktop verification' }
& $clientVerifier $python (Join-Path $sample 'http_fixture.py') $sample
if ($LASTEXITCODE -ne 0) { throw 'Desktop client verification failed' }

$portable = (Resolve-Path -LiteralPath (Join-Path $work 'outputs/Bingliao-Portable-x64-v2.0.3.exe')).Path
$portableVerifier = Join-Path $sample 'VerifyPortable.exe'
& $csc /nologo /platform:x64 /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll ("/out:" + $portableVerifier) (Join-Path $PSScriptRoot 'VerifyPortable.cs')
if ($LASTEXITCODE -ne 0) { throw 'Could not compile portable verification' }
& $portableVerifier $portable $sample
if ($LASTEXITCODE -ne 0) { throw 'Portable desktop verification failed' }
& $python -X utf8 -B (Join-Path $work 'verify_mesh.py') --app-dir $program
if ($LASTEXITCODE -ne 0) { throw 'Packaged peer/CLI verification failed' }

$verifiedFolder = (Resolve-Path -LiteralPath $sample).Path
$expectedParent = [IO.Path]::GetFullPath((Join-Path $work 'outputs'))
if ((Split-Path -Parent $verifiedFolder) -ne $expectedParent -or
    (Split-Path -Leaf $verifiedFolder) -notmatch '^bingliao-installer-test-[0-9a-f]{32}$' -or
    ((Get-Item -LiteralPath $verifiedFolder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unexpected verification fixture path'
}
Remove-Item -LiteralPath $verifiedFolder -Recurse -Force
