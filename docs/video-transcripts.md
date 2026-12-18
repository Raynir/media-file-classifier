# Video transcripts (E06-S09)

Transcripts let search find a video by what is said in it, in English or Russian (D029), and point to the moment. Audio is extracted with FFmpeg and transcribed in process with Whisper through Whisper.net (D007).

Status: audio extraction (T01) and the transcriber (T02) exist; speech detection (T03), segment storage and full-text search (T04, schema 31), the model catalogue entry and size choice (T05) and the Contains speech filter (T06) follow.

## Pieces

| Piece | Project | What it does |
|---|---|---|
| `IAudioExtractor`, `AudioWindow`, `AudioExtraction`, `AudioExtractionOptions`, `AudioFormat` | `Infrastructure.Abstractions/Audio` | The contract: an item's first audio track as 16 kHz mono float samples, handed over window by window. |
| `FfmpegAudioExtractor` | `Infrastructure.Media/Audio` | Runs the local FFmpeg (`-map 0:a:0? -ac 1 -ar 16000 -f s16le pipe:1`) and reads its standard output into one reused window buffer. |
| `ITranscriptionProvider`, `TranscriptionOptions`, `Transcript`, `TranscriptSegment` | `Infrastructure.Abstractions/AI` | The contract: one window in, a transcript with the detected language and timed segments out. |
| `TranscriptBuilder` | same | Joins the transcripts of overlapping windows. |
| `WhisperTranscriptionProvider`, `WhisperModelFile` | `Infrastructure.AI/Transcription` | Whisper.net on its CPU runtime. Not registered yet: T05 gives it the installed model through the model store. |

## Audio extraction

- **Streaming, not files:** FFmpeg writes raw 16-bit samples to a pipe. They are collected into windows of 10 minutes (about 38 MB of floats) that overlap by 5 seconds; a full window is handed over only when the next sample arrives, so only the last window is marked last and it never holds only the overlap. Memory stays bounded however long the video is. A file without a local path is copied to a temporary file first, as for frame sampling.
- **Outcomes:** `Extracted` (with the duration read; a damaged tail after readable audio keeps what was read and puts FFmpeg's message in `Detail`), `NoAudio` (the metadata says there is no audio, FFmpeg reports no audio stream, or the track is empty: not a failure), `FfmpegUnavailable` (D827, D881: FFmpeg isn't bundled; retry once it is installed) and `Failed` (a damaged file, or FFmpeg wrote nothing for 60 s).
- **Cancellation** stops FFmpeg. An exception thrown by the window handler stops FFmpeg and is rethrown unchanged.

## Transcription

- **Model:** a multilingual whisper.cpp ggml file. Loaded on first use and kept; each call makes its own Whisper state, so calls may run in parallel up to the AI concurrency.
- **Threads:** D870, as for ONNX: the logical processors but one, divided by the AI concurrency. On an i7-14700HX (28 logical) two clips took 15.9 s with 27 threads, 14.3 s with 8 and 19.3 s with 4.
- **Language:** detected per window unless `TranscriptionOptions.Language` names it. `TranscriptBuilder` takes the language of the windows with the most text.
- **Overlaps:** the cut is the middle of each overlap: a segment that starts before it comes from the earlier window, one that starts at or after it from the later.
- **Timing:** segment times are from the start of the media. Whisper times segments, not words, and the first segment starts at the window's start even over leading silence.
- **Speed (CPU, `ggml-small.bin`, i7-14700HX):** about 7 to 10 s per call on a 6-second clip; Whisper pads every call to a 30-second chunk, so long audio goes at about 3 to 4 times real time. Model size and GPU runtimes are T05's choice.

## Development

- **Sample media:** `tests/SampleMedia/video-speech-en.mp4` and `video-speech-ru.mp4` (synthetic Windows voices, made by `tools/sample-media/New-SpeechSamples.ps1`).
- **Test model:** put a multilingual ggml model in `models/whisper` at the repository root (git-ignored), or point `MFC_WHISPER_DIR` at its folder. `ggml-small.bin` is preferred:

  ```powershell
  New-Item -ItemType Directory -Force models/whisper
  Invoke-WebRequest https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin -OutFile models/whisper/ggml-small.bin
  ```

  The file is 487,601,967 bytes, SHA-256 `1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b`. Without it (as on CI) the Whisper tests skip; the audio tests skip without FFmpeg.
