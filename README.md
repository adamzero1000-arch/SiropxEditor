# SIROPX EDITOR - ULTRA PRO MAX (v0.1)

Premiere-style video editor for Windows. C# / .NET 8 / WPF (MVVM) + FFmpeg. Purple & black theme.

## Build (Windows)
1. Install **.NET 8 SDK** (and Visual Studio 2022 if you want the IDE).
2. Download an FFmpeg build (e.g. gyan.dev "release full") and copy **ffmpeg.exe + ffprobe.exe**
   into `src\Siropx.App\ffmpeg\`.
3. Double-click **build.bat**  ->  `dist\SiropxEditor.exe`
   (equivalent to `dotnet publish src\Siropx.App -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true`)
   Or open `SiropxEditor.sln` in Visual Studio and press F5 (set `Siropx.App` as startup project).

## Solution layout
| Project | What it is |
|---|---|
| `src/Siropx.Core` | Everything except pixels-on-screen: project model, timeline editing, undo/redo, FFmpeg render engine, media import (ffprobe, thumbnails, waveforms, proxies), view-models. Plain .NET 8, no WPF. |
| `src/Siropx.App` | The WPF UI: XAML, the custom timeline control, dialogs. |
| `tests/Siropx.SmokeTest` | Console test that drives Core + ViewModel against a real ffmpeg (needs ffmpeg in PATH). `dotnet run --project tests/Siropx.SmokeTest` |

## What works
* Import video / audio / images (probe, thumbnail, waveform). Project Media panel, double-click or "Add to Timeline".
* Source monitor with Mark In / Mark Out and Insert.
* Multitrack timeline: add/remove video + audio tracks, mute / hide / lock, drag to move (between tracks), trim by dragging edges, snapping, split (S), delete, ripple delete, zoom, scroll, playhead scrubbing.
* Speed change per clip (0.25x - 4x, audio pitch-corrected).
* Per-clip: opacity, scale, position, rotation, brightness / contrast / saturation, volume, audio fades.
* Effects: Blur, Grayscale, Sepia, Negative, Vignette, Sharpen, Flip H/V, Film noise (stackable, adjustable amount).
* Transitions (in and out, adjustable length): Fade, Dip to Black, Dip to White, Slide L/R/U/D, Zoom In.
* Text clips (font, size, colour, box, shadow, fades/slides).
* Audio mixer: per-track volume, mute, master volume (limiter on the mix).
* Program monitor: real frame render of the exact timeline at the playhead; "Play" renders a low-res preview from the playhead and plays it.
* Proxy files (540p) for faster previews.
* Export: MP4 / MKV / MOV, 720p - 4K, 24 - 120 fps, H.264 / H.265, CPU (x264/x265) or GPU (NVENC / QSV / AMF), quality + audio bitrate, progress bar, cancel.
* Save / Open (`.sxproj`), 60-second autosave with crash recovery prompt, relink missing media, unlimited-ish undo/redo (100 steps).
* Shortcuts: Space play, S split, Del delete, Shift+Del ripple delete, I/O marks, Left/Right frame step (Shift = 10), Home/End, Ctrl+Z/Y/S/O/N/E/I, +/- zoom.

## Honest limitations (not in this version)
* The UI layout is fixed with draggable splitters - panels are **not** dockable/floating.
* Playback is "render a preview, then play it" - not real-time scrubbing of effects.
* No keyframes / animated properties, no nested sequences, no multicam, no captions/SRT, no AI tools, no colour wheels/curves (only brightness/contrast/saturation), no live audio meters.
* Overlapping clips on one track are refused; dissolves are done by overlapping clips on different tracks.
* Text fonts: any `.ttf` in `C:\Windows\Fonts` by file name (arial, impact, segoeui, ...).

## Verification status
* **Verified here (Linux, real ffmpeg 6.1):** all of `Siropx.Core` including the view-models - 38 automated checks pass (probe, edits, undo, JSON round-trip, transitions, text, effects, audio mix, speed, partial renders, preview frames/video, proxy, full export, ViewModel button flows).
* **NOT compiled by me:** `Siropx.App` (XAML + WPF code). WPF cannot be built on the Linux sandbox used to write this. The C# was syntax-checked and the XAML is well-formed, but a first Windows build may show small errors. If it does, send me the exact compiler output and I'll fix it.
