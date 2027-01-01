# Network test media

Synthetic test patterns and tones. No third-party content. Generated with ffmpeg 9.0.1:

```bash
FF="ffmpeg -hide_banner -loglevel error -y"
$FF -f lavfi -i testsrc=size=64x48:rate=5 -f lavfi -i sine=frequency=440:sample_rate=22050 -t 60 -map_metadata -1 \
  -fflags +bitexact -flags:v +bitexact -c:v libx264 -preset veryslow -pix_fmt yuv420p -g 10 -keyint_min 10 \
  -sc_threshold 0 -crf 40 -bf 0 -c:a aac -ac 1 -b:a 16k -movflags +faststart clip.mp4
$FF -i clip.mp4 -c copy -fflags +bitexact -f hls -hls_time 2 -hls_list_size 0 -hls_flags single_file \
  -hls_playlist_type vod -hls_segment_filename stream.ts vod.m3u8
$FF -f lavfi -i sine=frequency=440:sample_rate=22050 -t 10 -c:a libmp3lame -ac 1 -b:a 16k -write_xing 0 -id3v2_version 0 audio.mp3
```

- `clip.mp4`: 60 s, 64x48, index at the front.
- `stream.ts` with `vod.m3u8`: the same clip as thirty 2-second segments. The test server also cuts live streams from it.
- `audio.mp3`: 10 s of tone, repeated for live audio.
