$ErrorActionPreference = "Stop"
Set-DisplayResolution -Width 1920 -Height 1080 -Force
$ff = "$PWD\dist\ffmpeg\ffmpeg.exe"
$d = "$env:TEMP\demo"; New-Item -ItemType Directory -Force $d | Out-Null
& $ff -loglevel error -y -f lavfi -i "gradients=s=1280x720:d=8:c0=0x1e1b4b:c1=0xf97316:speed=0.02" -pix_fmt yuv420p "$d\intro.mp4"
& $ff -loglevel error -y -f lavfi -i "mandelbrot=s=1280x720:r=30" -t 8 -pix_fmt yuv420p "$d\fractal.mp4"
& $ff -loglevel error -y -f lavfi -i "sine=f=220:d=16" -af "tremolo=f=2:d=0.9" "$d\music.wav"
foreach ($n in "intro","fractal") { & $ff -loglevel error -y -ss 2 -i "$d\$n.mp4" -frames:v 1 -vf scale=160:-1 "$d\$n.jpg" }
& $ff -loglevel error -y -i "$d\music.wav" -filter_complex "showwavespic=s=2400x120:colors=0xDDD6FE" -frames:v 1 "$d\music.png"
function media($id, $file, $video, $dur, $thumb, $wave) {
  @{ Id=$id; Path="$d\$file"; Name=$file; Duration=$dur; Width=1280; Height=720; Fps=30; HasVideo=$video; HasAudio=(-not $video); ThumbPath=$thumb; WaveformPath=$wave }
}
$a="11111111-1111-1111-1111-111111111111"; $b="22222222-2222-2222-2222-222222222222"; $m="33333333-3333-3333-3333-333333333333"
function track($name, $kind, $clips) { @{ Id=[guid]::NewGuid().ToString(); Name=$name; Kind=$kind; Volume=1; Clips=@($clips) } }
$p = @{ Name="Demo"; Width=1920; Height=1080; Fps=30; MasterVolume=1
  Media=@((media $a "intro.mp4" $true 8 "$d\intro.jpg" $null), (media $b "fractal.mp4" $true 8 "$d\fractal.jpg" $null), (media $m "music.wav" $false 16 $null "$d\music.png"))
  Tracks=@(
    (track "V2" "Video" @{ Id=[guid]::NewGuid().ToString(); Kind="Text"; Name="Text"; Text="SIROPX EDITOR"; Start=1; TextDuration=5; FontSize=120; TransitionIn="Fade" }),
    (track "V1" "Video" @(
      @{ Id=[guid]::NewGuid().ToString(); MediaId=$a; Name="intro.mp4"; Start=0; SourceLength=8; TransitionOut="Iris" },
      @{ Id=[guid]::NewGuid().ToString(); MediaId=$b; Name="fractal.mp4"; Start=8; SourceLength=8; TransitionIn="WipeRight"; Effects=@(@{Type="Vignette"; Amount=3}) })),
    (track "A1" "Audio" @{ Id=[guid]::NewGuid().ToString(); MediaId=$m; Name="music.wav"; Start=0; SourceLength=16; AudioFadeIn=2; AudioFadeOut=3 }),
    (track "A2" "Audio" @())) }
New-Item -ItemType Directory -Force "$env:APPDATA\SiropxEditor" | Out-Null
$p | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 "$env:APPDATA\SiropxEditor\autosave.sxproj"

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type 'using System; using System.Runtime.InteropServices; public class W { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h); }'
function shot($name) {
  $r = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $img = New-Object System.Drawing.Bitmap $r.Width, $r.Height
  [System.Drawing.Graphics]::FromImage($img).CopyFromScreen(0, 0, 0, 0, $img.Size)
  $img.Save("$PWD\$name.png")
}
Get-Process | Where-Object MainWindowHandle -ne 0 | ForEach-Object { [W]::ShowWindow($_.MainWindowHandle, 6) | Out-Null }
$app = Start-Process "$PWD\dist\SiropxEditor.exe" -PassThru
Start-Sleep 20
shot "startup"
(New-Object -ComObject WScript.Shell).AppActivate($app.Id) | Out-Null
[System.Windows.Forms.SendKeys]::SendWait("{ENTER}")   # accept "recover project"
Start-Sleep 8
$app.Refresh()
[W]::ShowWindow($app.MainWindowHandle, 3) | Out-Null
[W]::SetForegroundWindow($app.MainWindowHandle) | Out-Null
[System.Windows.Forms.SendKeys]::SendWait("{RIGHT 90}")
Start-Sleep 12
shot "screenshot"
if ($app.HasExited) { throw "app exited" }
Stop-Process $app.Id
