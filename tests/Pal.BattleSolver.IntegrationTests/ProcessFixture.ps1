param(
    [ValidateSet('InheritedParent', 'InheritedChild', 'Live', 'Output')][string]$Mode,
    [string]$ChildPidFile
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
switch ($Mode) {
    'InheritedParent' {
        [Console]::Out.WriteLine('parent stdout')
        [Console]::Error.WriteLine('parent stderr')
        $start = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
        $start.UseShellExecute = $false
        foreach ($argument in @('-NoProfile', '-NonInteractive', '-File', $PSCommandPath, '-Mode', 'InheritedChild', '-ChildPidFile', $ChildPidFile)) {
            $start.ArgumentList.Add($argument)
        }
        $child = [Diagnostics.Process]::Start($start)
        [IO.File]::WriteAllText($ChildPidFile, [string]$child.Id)
        $child.Dispose()
        exit 0
    }
    'InheritedChild' {
        [Console]::Out.WriteLine('child stdout')
        [Console]::Error.WriteLine('child stderr')
        # Finite even against the old unbounded capture; the owning test also cleans up this PID.
        Start-Sleep -Seconds 6
    }
    'Live' {
        [Console]::Out.WriteLine('live stdout')
        [Console]::Error.WriteLine('live stderr')
        Start-Sleep -Seconds 6
    }
    'Output' {
        [Console]::Out.WriteLine('正常 stdout 中文')
        [Console]::Error.WriteLine('正常 stderr 中文')
        # Exceed both OS pipe buffers; capture must drain both concurrently without altering UTF-8 bytes.
        for ($block = 0; $block -lt 4; $block++) {
            [Console]::Out.Write(('O' * 65536))
            [Console]::Error.Write(('E' * 65536))
        }
        exit 7
    }
}
