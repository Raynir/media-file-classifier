# Model licenses

The pre-release license check of every model in [`catalog/model-catalog.json`](../catalog/model-catalog.json) (E19-S03-T03, D030). D030 allows non-commercial models for personal use, but every one must be replaced or re-licensed before a public or commercial release. The app ships no model and never re-hosts one: each file is downloaded from the publisher's own hosting. Third-party notices: [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md).

**Result (checked 2026-12-12, for 1.6.0):** every catalogue model allows commercial use. None is non-commercial.

## Verdicts

| Model (catalogue ID) | Files from | License | Where it's stated | Verdict |
|---|---|---|---|---|
| SigLIP 2 base patch16-256 (`siglip2-base-patch16-256`) | [onnx-community/siglip2-base-patch16-256-ONNX](https://huggingface.co/onnx-community/siglip2-base-patch16-256-ONNX), an ONNX export of [google/siglip2-base-patch16-256](https://huggingface.co/google/siglip2-base-patch16-256) | Apache-2.0 | Google's model card (license tag `apache-2.0`). The export states no license: it has no license tag, no LICENSE file and nothing in its README. | **Commercial use allowed.** A format conversion of Apache-2.0 weights stays under Apache-2.0, and the exporter grants nothing narrower. The missing statement on the export is noted, not a blocker (confirmed by the user). |
| PP-OCRv5 mobile, Eastern European and Slavic (`pp-ocrv5-mobile-eslav`): `ch_PP-OCRv5_det_mobile.onnx`, `eslav_PP-OCRv5_rec_mobile.onnx` | [RapidAI/RapidOCR on ModelScope](https://www.modelscope.cn/models/RapidAI/RapidOCR), ONNX conversions of PaddleOCR's models (D357) | Apache-2.0 | PaddlePaddle's model cards [PP-OCRv5_mobile_det](https://huggingface.co/PaddlePaddle/PP-OCRv5_mobile_det) and [eslav_PP-OCRv5_mobile_rec](https://huggingface.co/PaddlePaddle/eslav_PP-OCRv5_mobile_rec) (license tag `apache-2.0`). RapidOCR's [model license notice](https://github.com/RapidAI/RapidOCR/blob/main/python/MODEL_LICENSES.md) declares every model in its [registry](https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml) Apache-2.0, and both files are in it. RapidOCR's code is [Apache-2.0](https://github.com/RapidAI/RapidOCR/blob/main/LICENSE). | **Commercial use allowed.** The registry's ONNX entries need no separate character dictionary. PaddleOCR's own `ppocrv5_eslav_dict.txt` is in its [Apache-2.0 repository](https://github.com/PaddlePaddle/PaddleOCR/tree/main/ppocr/utils/dict). |
| Florence-2 base fine-tuned (`florence2-base-ft`) | [onnx-community/Florence-2-base-ft](https://huggingface.co/onnx-community/Florence-2-base-ft), an ONNX export of [microsoft/Florence-2-base-ft](https://huggingface.co/microsoft/Florence-2-base-ft) | MIT | Microsoft's [LICENSE](https://huggingface.co/microsoft/Florence-2-base-ft/blob/main/LICENSE) file and license tag; the export's license tag `mit`. | **Commercial use allowed.** |
| Florence-2 large fine-tuned (`florence2-large-ft`) | [onnx-community/Florence-2-large-ft](https://huggingface.co/onnx-community/Florence-2-large-ft), an ONNX export of [microsoft/Florence-2-large-ft](https://huggingface.co/microsoft/Florence-2-large-ft) | MIT | Microsoft's [LICENSE](https://huggingface.co/microsoft/Florence-2-large-ft/blob/main/LICENSE) file and license tag; the export's license tag `mit`. | **Commercial use allowed.** |
| Whisper tiny, base, small, medium, large v3 turbo and large v3 (`whisper-tiny` … `whisper-large-v3`): `ggml-*.bin` | [ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp), ggml conversions of OpenAI's [Whisper](https://github.com/openai/whisper) models (E06-S09-T05) | MIT | OpenAI's [LICENSE](https://github.com/openai/whisper/blob/main/LICENSE) file (weights and code both MIT); the conversion repository's license tag `mit`. | **Commercial use allowed.** |
| Silero VAD 5.1.2 (`ggml-silero-v5.1.2.bin`, shipped with the app, not in the catalogue) | [ggml-org/whisper-vad](https://huggingface.co/ggml-org/whisper-vad), a ggml conversion of [snakers4/silero-vad](https://github.com/snakers4/silero-vad) | MIT | Silero's [LICENSE](https://github.com/snakers4/silero-vad/blob/master/LICENSE) file; the conversion's license tag `mit`. | **Commercial use allowed.** |

## Obligations

- **Apache-2.0** (SigLIP 2, PP-OCRv5): a copy of the license and the upstream notices go with any redistribution of the files. The app doesn't redistribute them: users download them from the publisher. The license name and URL are shown in the app from the catalogue.
- **MIT** (Florence-2): the copyright and permission notice go with copies of the files. Again the app doesn't redistribute them.
- Neither license grants trademark rights, so the app names the models only to say which model it uses.

## Keeping it current

- A model that enters the catalogue gets a row here and in THIRD_PARTY_NOTICES.md, after its license is checked on the original publisher's page and on the page the files come from.
- `ModelCatalogTests.Embedded_EveryModel_HasAReviewedCommercialLicense` fails when a catalogue entry's license isn't one reviewed here (Apache-2.0, MIT). Add a license to that list only after recording its verdict in this file.
- Check again before each public release: model cards can change.
