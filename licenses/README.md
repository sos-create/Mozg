# Third-party components and model notices

Mozg bundles the following third-party components. Their source is compiled into or packaged beside Mozg; no separate user installation is required.

## llama.cpp
- Release: b13504
- Pinned source commit: 53e4a1aa6f88a40e9046d23f43b28e9d6c32b8ee
- Project: https://github.com/ggml-org/llama.cpp
- Windows x64 runtime: official release archive `llama-b13504-bin-win-vulkan-x64.zip`, SHA-256 pinned in `.github/workflows/build.yml`
- License: MIT
- License text: [llama.cpp-LICENSE.txt](llama.cpp-LICENSE.txt)

## whisper.cpp
- Version: v1.9.6
- Project: https://github.com/ggml-org/whisper.cpp
- License: MIT
- License text: [whisper.cpp-LICENSE.txt](whisper.cpp-LICENSE.txt)

## Qwen3-VL-2B-Instruct
- Model: Qwen3-VL-2B-Instruct GGUF, Q8_0 language model and Q8_0 visual projector.
- Model repository: https://huggingface.co/ggml-org/Qwen3-VL-2B-Instruct-GGUF
- Base model: https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct
- Pinned model revision: `ea6a11058182570be6436b9a2e4ee7f7b49f908d`
- License: Apache License 2.0
- License text: [Qwen3-VL-LICENSE.txt](Qwen3-VL-LICENSE.txt)
- The exact model revision and expected SHA-256 values are pinned in `src/Mozg.App/Core/ModelCatalog.cs`.

## Whisper base speech model
- Model repository: https://huggingface.co/ggerganov/whisper.cpp
- Original model project: https://github.com/openai/whisper
- License: MIT
- License text: [whisper-model-LICENSE.txt](whisper-model-LICENSE.txt)
- The exact model revision and expected SHA-256 value are pinned in `src/Mozg.App/Core/ModelCatalog.cs`.

## Vulkan runtime
- The Vulkan backend DLL is included in the pinned official llama.cpp runtime archive.
- At runtime Mozg uses the Vulkan loader and driver supplied by the user's graphics driver. The CPU fallback uses a separate copy of the runtime without Vulkan backend DLLs.
