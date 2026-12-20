# Video transcripts (E06-S09)

Transcripts let search find a video by what is said in it, in English or Russian (D029), and point to the moment. Audio is extracted with FFmpeg and transcribed in process with Whisper through Whisper.net (D007).

Status: audio extraction (T01), the transcriber (T02), speech detection (T03) and the `transcript` analyzer with segment storage and search (T04, schema 31) exist; the model catalogue entry and size choice (T05, which registers the Whisper provider) and the Contains speech filter and Transcript tab (T06) follow. Until T05, the analyzer skips every video with NoProvider.

## Pieces

| Piece | Project | What it does |
|---|---|---|
| `IAudioExtractor`, `AudioWindow`, `AudioExtraction`, `AudioExtractionOptions`, `AudioFormat` | `Infrastructure.Abstractions/Audio` | The contract: an item's first audio track as 16 kHz mono float samples, handed over window by window. |
| `FfmpegAudioExtractor` | `Infrastructure.Media/Audio` | Runs the local FFmpeg (`-map 0:a:0? -ac 1 -ar 16000 -f s16le pipe:1`) and reads its standard output into one reused window buffer. |
| `ITranscriptionProvider`, `TranscriptionOptions`, `Transcript`, `TranscriptSegment` | `Infrastructure.Abstractions/AI` | The contract: one window in, a transcript with the detected language and timed segments out. |
| `TranscriptBuilder` | same | Joins the transcripts of overlapping windows. |
| `ISpeechDetector`, `SpeechSpan` | `Infrastructure.Abstractions/Audio` | The contract: where people speak in a window, timed from the start of the media. |
| `TranscriptSpeechFilter` | `Infrastructure.Abstractions/AI` | Keeps the transcript segments that overlap detected speech, without sound tags. |
| `SileroSpeechDetector` | `Infrastructure.AI/Transcription` | The Silero VAD model through Whisper.net's VAD; the model ships with the app. |
| `WhisperTranscriptionProvider`, `WhisperModelFile` | `Infrastructure.AI/Transcription` | Whisper.net on its CPU runtime, after speech detection. Not registered yet: T05 gives it the installed model through the model store. |
| `Transcript`, `TranscriptSegment`, `TranscriptKind`, `ItemTranscript` | `Domain/Transcripts` | What a video's last transcription found: speech with its timed segments, no speech, or no audio. |
| `TranscriptItemAnalyzer` | `UseCases/Analysis/Pipeline` | The `transcript` analyzer: audio windows → transcription → `TranscriptBuilder` → stored with its run. |
| `ITranscriptRepository`, `TranscriptSegmentMatch` | `Infrastructure.Abstractions/Repositories` | Reads a transcript, and finds the segment of each item that best matches a search. |
| `TranscriptSegmentIndex`, `TranscriptRepository` | `Infrastructure.DataAccess` | Writes the tables and the segments' keyword index in the run's write; the BM25 lookup. |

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

## Speech detection (T03)

Whisper writes something for any audio: on music, noise, silence or a tone it makes up text, and on noise it can loop for minutes. Its own no-speech threshold (`WithNoSpeechThreshold`) changed nothing on the clips below. So every window goes through voice activity detection first:

- **Model:** Silero VAD 5.1.2 as `ggml-silero-v5.1.2.bin` (885 KB, MIT, [ggml-org/whisper-vad](https://huggingface.co/ggml-org/whisper-vad)), run by Whisper.net's `WhisperVadFactory` on the same native runtime as Whisper. It **ships with the app** in the `speech` folder next to the binaries (committed as `src/MediaFileClassifier.Infrastructure.AI/Transcription/ggml-silero-v5.1.2.bin`), unlike the downloaded models, and is checked against its SHA-256 (`29940d98d42b91fbd05ce489f3ecf7c72f0a42f027e4875919a28fb4c04ea2cf`) when loaded.
- **Gate:** a window with no detected speech gives an empty transcript, and Whisper doesn't run on it. A video in which no window has speech is "no speech".
- **Filter:** in a window with speech, Whisper transcribes the whole window, and only its segments that overlap the detected speech (widened by 1 s on each side, as Whisper times segments loosely) are kept. Sound tags, such as "(upbeat music)", "[BLANK_AUDIO]", "*applause*" or "♪", are taken out of the text, and a segment left with no letter or digit is dropped.

Measured on the CPU (i7-14700HX, `ggml-small.bin`, 8 threads):

| Clip | Silero VAD | Whisper alone |
|---|---|---|
| `video-music.mp4` (12 s of synthesized music) | no speech, 0.2 s | "(upbeat music)", 16 s |
| the same music looped to 36 s | no speech, 1.2 s | four segments of made-up Sinhala and Khmer text, 226 s |
| pink noise, 15 s | no speech, 0.05 s | "Municipality of Kilokl Omaha…", 97 s |
| silence, 30 s | no speech | "[BLANK_AUDIO]" |
| 440 Hz tone, 2 s (`video-short.mp4`) | no speech | "(Bell)" |
| `video-speech-en.mp4` / `video-speech-ru.mp4` | 3.9 s / 3.8 s of speech from 1.09 s | the right text |
| the same speech over the music at −6 dB | 4.2 s / 3.9 s of speech | the right text |

## Storage and search (T04)

- **Analyzer:** `transcript` runs after OCR in the analysis profile, on videos only (NotApplicable `NotVideo` for anything else), in the AI pool. It's on by default (D895); a profile stored before it gets it turned on when read. It doesn't decide whether an item is Indexed.
- **Outcomes:** speech → Done, a `Speech` transcript and the run's `Transcript` field value (its segments, one per line); no speech → Done, `NoSpeech`; no audio track → Done, `NoAudio`; the last two store no text, so they replace an earlier run's. FFmpeg missing → Failed `FfmpegUnavailable`, retryable, the item isn't failed (redone with the videos once FFmpeg is installed, as for frames, D881); audio FFmpeg can't read → Failed `AudioFailed`, not retryable, the item isn't failed. A missing model throws `ModelMissing`, which the stage records as Skipped.
- **Tables (schema 31):** `transcript` (one row per video: run, kind, language) and `transcript_segment` (`id`, item, index from 0, start and end in ms, text), deleted with the item. The run isn't a foreign key: an item's runs are rewritten on every metadata change. Each transcription replaces the rows in the run's write (`IAnalyzerStateRepository.StoreTranscriptRunAsync`), also when the run is staged for review: the transcript isn't a suggestion.
- **Keyword index:** `transcript_segment_text` is an FTS5 table of each segment's text and Russian stems, with `search_text`'s tokenizer and prefixes; its rowid is the segment's `id` (an alias of the rowid, so VACUUM keeps it), and the `transcript_segment_delete` trigger removes the row with its segment, also on the item's cascade. A search rebuild recreates and refills it (`SearchSchema`).
- **Moment of a hit:** `ITranscriptRepository.FindMatchingSegmentsAsync(items, terms)` matches any of the words the way search does (prefix, Russian stem, `ё` folded) and returns each item's best segment by BM25 (stem-only matches weigh less), for the match explanation's "jump to the moment" (E09-S06). It reads only the item's rows: one item's segments have consecutive IDs, so the MATCH is pinned to that rowid range.
- **Search itself** is unchanged: the transcript text is in `search_text.transcript` with its own BM25 weight.

## Model sizes and wiring (T05)

- **Catalogue:** six entries of purpose `Transcription` (`whisper-tiny`, `-base`, `-small`, `-medium`, `-large-v3-turbo`, `-large-v3`), each with one `standard` tier holding the ggml file (role `model`), hash-locked at a pinned `ggerganov/whisper.cpp` revision (D833). Sizes: 78 MB, 148 MB, 488 MB, 1.5 GB, 1.6 GB, 3.1 GB.
- **Choice:** the app setting `ai.speechModel` (`SpeechSettings.Model`) holds the model ID in use. `SpeechModelSelection` (Infrastructure.AI) turns it into the file the provider loads. While the setting is empty, the first size that gets installed is chosen and stored (Small if installed, Base on computers under 8 GB of memory); after that a chosen size that is not installed means no model, so deleting the one in use stops transcription instead of switching silently (D891).
- **Provider:** `AddAi` registers `WhisperTranscriptionProvider` with that file source, the bundled `SileroSpeechDetector` and D870 thread counts. A model change is picked up by the next call; the replaced factory is released once no call runs.
- **Runtime:** CPU only (D899). Measured on an RTX 4070 laptop with `ggml-small` and a 6 s clip: CPU 13.7–15.6 s, Vulkan 12.8–15.8 s, so no gain; Vulkan adds 58 MB and CUDA 155 MB plus the user's CUDA 12 install.
- **Re-transcribing:** `CurrentProvenance` includes the `transcript` analyzer when its provider has an installed model, so transcripts of another size are outdated; indexed videos that were never transcribed (and did not fail for good) count too. The model settings offer `RetranscribeVideosCommand` for the videos another size transcribed (transcript step only); the profile page's re-index offer covers all outdated work.
## Transcript tab and filter (T06)

- **Filter:** `ContainsSpeechFilter` (`has-speech`, order 545, Boolean) is `EXISTS` on `transcript` with `kind = 0` (Speech), so items whose run found no speech or no audio are left out.
- **Tab:** `GetItemTranscriptQuery` returns a `TranscriptTabState` and the stored transcript. A stored result always shows (it stays readable whatever the setup is now). Otherwise the order is: FFmpeg missing, switched off in the profile, no speech provider (or every one waiting for its model), the analyzer's last run failed, not transcribed yet. `TranscriptTabViewModel` (owned by `DetailsPanelViewModel`, shown for videos only) turns that into lines, the header, Copy and the state page.
- **Seam for MFC-155 T04 (seek):** a chosen line raises `TranscriptTabViewModel.SegmentChosen` with the row's `Index` and `Start`; the panel doesn't connect it to the player yet, and "Follow playback" is not built.
- **Profile switch:** the analysis profile editor lists `transcript` as a fourth card with only the switch (no provider or model choice: the model is chosen in the speech recognition settings, T05).
- **Not built here:** the Transcribing/Waiting states with progress and Cancel, the Technical "Speech" row, and Download model (needs T05's catalogue entry).

## Development

- **Sample media:** `tests/SampleMedia/video-speech-en.mp4` and `video-speech-ru.mp4` (synthetic Windows voices, made by `tools/sample-media/New-SpeechSamples.ps1`), and `video-music.mp4` (synthesized music with no voice, made by `tools/sample-media/New-MusicSample.ps1`).
- **Test model:** put a multilingual ggml model in `models/whisper` at the repository root (git-ignored), or point `MFC_WHISPER_DIR` at its folder. `ggml-small.bin` is preferred:

  ```powershell
  New-Item -ItemType Directory -Force models/whisper
  Invoke-WebRequest https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin -OutFile models/whisper/ggml-small.bin
  ```

  The file is 487,601,967 bytes, SHA-256 `1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b`. Without it (as on CI) the Whisper tests skip; the audio tests skip without FFmpeg. The speech detector's model is in the repository, so its tests on generated audio run everywhere.
