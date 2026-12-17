# Model delivery

How the app gets its AI models (E19-S03): the catalogue, catalogue updates without an app release, and resumable downloads. Model licenses are in [model-licenses.md](model-licenses.md).

## The catalogue

[`catalog/model-catalog.json`](../catalog/model-catalog.json) lists every model the app can download: ID, version, purpose, license, and per tier the files with their URL, size and SHA-256 (D229, D286). The app embeds this file when it is built. URLs point at a fixed publisher revision (`/resolve/<40-hex>/`), so a file's hash can't drift. Models come only from the publisher's own hosting (D030).

The top-level `revision` counts catalogue changes. Raise it with every change to the file.

## Catalogue updates without an app release (E19-S03-T01)

The same file on the `main` branch is the **published catalogue**:
`https://raw.githubusercontent.com/Raynir/media-file-classifier/main/catalog/model-catalog.json`.

- **Fetch:** after startup the app fetches it in the background (30-second timeout) and caches it as `%LOCALAPPDATA%\MediaFileClassifier\cache\model-catalog.json`. Only a file that reads as a catalogue replaces the cache. Offline, or when the fetch fails, the app logs one line and keeps the catalogue it has.
- **Apply:** at the next start, the app reads the cache once. It applies only if its `revision` is higher than the embedded one, so an app release that fixes the URL itself wins over an older cache. Entries never change while the app runs.
- **Hash-locked:** the published catalogue can only change the **URL** of a file whose size and SHA-256 the embedded catalogue already has. The new URL must be `https` on a publisher's host (`huggingface.co`, `modelscope.cn`, and their subdomains), without a port or user name. Anything else in the file is ignored: new models, new versions, changed hashes, licenses and names. Those need an app release. So a changed or tampered published file can't make the app install a file the release doesn't vouch for.

### Moving a URL

1. Start a `hotfix/<version>` branch from `main` (D064), change the URL in `catalog/model-catalog.json` and raise `revision`.
2. Check that the new URL serves the same bytes: run `MFC_NETWORK_TESTS=1 dotnet test --filter-class "*ModelCatalogTests"`.
3. Merge it into `main` (and back into `develop`). Running apps pick it up on their next start after their next fetch. GitHub's raw file cache can delay this by a few minutes.

## Resumable downloads (E19-S03-T02)

`ModelDownloader` downloads a tier's files into `<model store>\.downloads\<model>\<version>\<tier>\`, then has the model store move them in.

- **Resume:** files stay there when a download is interrupted, whatever the cause: a network failure, a cancel, or the app closing. The next download of the same tier hashes the bytes it already has and asks the server for the rest with an HTTP `Range` request. A server that ignores the range (answers `200`) or rejects it (`416`) gets the file again from the start.
- **Retries:** a network failure (no answer, an error status, a dropped connection or a stall) is retried 3 times within one download, after 2, 4 and 8 seconds, each time from where the file got to.
- **Verification:** every file is checked against the catalogue's size and SHA-256 once it is complete. A file with the wrong size or hash is deleted. If it was resumed, the bytes kept from the earlier try may be what was damaged (e.g. after a power loss), so it is downloaded once more from the start. Otherwise, or if that fails too, the download fails with a hash mismatch, and the next try starts the file again.
- **Cleanup:** a successful download deletes its folder. A folder in `.downloads` that hasn't been written for 7 days is deleted by the next download.

## Automatic tier selection (E19-S03-T04)

`ModelTierAdvisor` (UseCases) picks the tier to download from the hardware, so nobody has to know what a tier is:

- **Provider:** the execution provider chosen in Settings › Hardware, else the detected one (DirectML on a graphics card with at least 2 GB of its own memory, else the CPU).
- **Tier:** the catalogue's default tier if it suits that provider, else the first tier in catalogue order that does, else the default tier. A CPU-only computer gets SigLIP 2 `standard` (fp32, 1.5 GB); a computer with a suitable graphics card gets `compact` (fp16 text tower, 0.9 GB). Models with one tier always get it.
- **First use:** the model banner's Download and its consent window (`GetModelOfferQuery`, `DownloadModelCommand` without a tier) get that tier, so the size shown is the size downloaded. A tier chosen in Settings › Hardware still wins for the embedding model. The model management page downloads the tier its row names, as before.
- **Setup wizard:** `RecommendModelTierQuery` returns the provider, the graphics card, processors and memory, the recommended tier, the tier chosen in the settings, and every tier with its size, whether it can run here (a GPU tier can't run on the CPU, D289) and whether it is installed. The wizard's hardware step (D845) shows it.

A GPU computer that only has `compact` has no CPU tier to fall back to if DirectML later fails (D289); the model management page can still download `standard`.
