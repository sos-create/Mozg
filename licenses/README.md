# Third-party components and model notices

Mozg bundles the following third-party components. Their source is compiled into or packaged beside Mozg; no separate user installation is required.

## llama.cpp
- Release: b13504
- Pinned source commit: 53e4a1aa6f88a40e9046d23f43b28e9d6c32b8ee
- Project: https://github.com/ggml-org/llama.cpp
- Windows x64 runtime: official release archive llama-b13504-bin-win-cpu-x64.zip
- Archive SHA-256: f8647c89d4667cfcde779ac2b748cf200972604cb6e3ecda672c04af958f2226
- License: MIT
- License text: llama.cpp-LICENSE.txt

## whisper.cpp
- Version: v1.9.6
- Project: https://github.com/ggml-org/whisper.cpp
- License: MIT
- License text: whisper.cpp-LICENSE.txt

## Qwen3-VL-2B-Instruct
- Model: Qwen3-VL-2B-Instruct GGUF, Q4_K_M language model and Q8_0 visual projector. The complete model files are included in the offline Windows installer.
- Model repository: https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF
- Base model: https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct
- Pinned model revision: d38d39f5972e27cd58023f9b1e9f994b0c85ca47
- License: Apache License 2.0
- License text: Qwen3-VL-LICENSE.txt
- Exact model revision and expected SHA-256 values are pinned in src/Mozg.App/Core/ModelCatalog.cs.

## Whisper base speech model
- Model repository: https://huggingface.co/ggerganov/whisper.cpp
- Original model project: https://github.com/openai/whisper
- License: MIT
- License text: whisper-model-LICENSE.txt
- Exact model revision and expected SHA-256 value are pinned in src/Mozg.App/Core/ModelCatalog.cs.
