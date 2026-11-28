# `demo.mp4` — how it was produced

**This clip is NOT a screen recording.** It is assembled from real frames rendered by the
application itself: during one real read-only diagnosis the window exports its live client area to
PNG at a fixed cadence (`--record`), and `ffmpeg` turns those frames into H.264.

That distinction matters for an honesty-critical UI: a screen recording can hide a stutter or a
skipped state, while a frame sequence with a known rate and a known capture mode can be audited
frame by frame.

## What the frames contain

| Segment | What happens | Where it comes from |
| --- | --- | --- |
| 0–2 s | Home at rest: nothing animates (the frame pump is unhooked) | idle state |
| 2–8 s | A real ten-group diagnosis runs: rows land one by one, the rim arc grows, the aperture settles, the list marks animate in | real probes (`InstrumentRunner`), real timings |
| 5–10 s | One check group is expanded and collapsed (disclosure animation, real evidence inside) | `IsExpanded` on row 3 |
| 11–15 s | Navigation to the 检查 page and back to the control centre | `Section` switch, 220 ms fade + 6 px rise |
| last 2 frames | Finished state after `MotionPump.SettleAll()` | post-run |

The arc never runs ahead of the concluded count: the painted value is a monotone approach
(`Oklab.Approach`), so every frame shows `≤` the real number of concluded checks.

## Commands

```powershell
# 1. record real frames while a real diagnosis runs
ProxyDoctor.exe --record .\frames --record-seconds 18 --record-fps 6 --motion --size 1280x800

# 2. assemble. 1268x765 is odd, H.264 needs even dimensions, so scale to 1280x772.
#    The capture loop really runs at ~5.33 fps (RenderTargetBitmap + PNG encoding take ~35 ms),
#    so the output rate is set to that value instead of 6 to keep real-time speed: 96/5.333 = 18.0 s.
ffmpeg -y -framerate 5.333 -i .\frames\frame-%04d.png `
       -vf "scale=1280:772:flags=lanczos" `
       -c:v libx264 -preset slow -crf 20 -pix_fmt yuv420p -movflags +faststart `
       .\desktop\docs\demo.mp4
```

`--motion` forces animation on even when Windows' "show animations" setting is off, so the clip is
reproducible on a machine with reduced motion. `frames.txt` next to the PNGs records the frame count,
the fps and the requested duration.

## Playback facts (measured with ffprobe)

* container: MP4 (H.264 High, `yuv420p`, `+faststart`), 377 KB
* 1280×772, 5.33 fps, **18.0 s**, 96 source frames
* no audio, no cursor, no title cards — only the application's own client area

