param([int]$ProcessId)
Add-Type @"
using System; using System.Text; using System.Runtime.InteropServices;
public static class W {
  public delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
}
"@
$targets = New-Object System.Collections.Generic.List[object]
[W]::EnumWindows({ param($h, $l)
  $procId = 0; [void][W]::GetWindowThreadProcessId($h, [ref]$procId)
  if ($procId -eq $ProcessId -and [W]::IsWindowVisible($h)) {
    $sb = New-Object System.Text.StringBuilder 256; [void][W]::GetWindowText($h, $sb, 256)
    $targets.Add([pscustomobject]@{ Handle = $h; Title = $sb.ToString() })
  }
  return $true }, [IntPtr]::Zero) | Out-Null
$targets | ForEach-Object { "window: '$($_.Title)'" }
$main = $targets | Where-Object { $_.Title -eq 'Tome Foundry' } | Select-Object -First 1
if ($main) { [void][W]::PostMessage($main.Handle, 0x10, [IntPtr]::Zero, [IntPtr]::Zero); "WM_CLOSE sent to main window" }
