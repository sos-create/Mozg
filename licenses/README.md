# Third-party components and model notices

Mozg bundles the following third-party components. Their source is compiled into or packaged beside Mozg; no separate user installation is required.

## llama.cpp
- Version: v1.2.0
- Project: https://github.com/ggml-org/llama.cpp
- License: MIT
- License text: [llama.cpp-LICENSE.txt](llama.cpp-LICENSE.txt)

## whisper.cpp
- Version: v1.9.6
- Project: https://github.com/ggml-org/whisper.cpp
- License: MIT
- License text: [whisper.cpp-LICENSE.txt](whisper.cpp-LICENSE.txt)

## Qwen3-VL-2B-Instruct
- Model: Qwen3-VL-2B-Instruct GGUF, Q4_K_M language model and Q8_0 visual projector
- Project: https://github.com/QwenLM/Qwen3-VL
- License: Apache License 2.0
- License text: [Qwen3-VL-LICENSE.txt](Qwen3-VL-LICENSE.txt)
- The exact model revision and expected SHA-256 values are pinned in src/Mozg.App/Core/ModelCatalog.cs.

## Whisper base speech model
- Model repository: https://huggingface.co/ggerganov/whisper.cpp
- Original model project: https://github.com/openai/whisper
- License: MIT
- License text: [whisper-model-LICENSE.txt](whisper-model-LICENSE.txt)
- The exact model revision and expected SHA-256 value are pinned in src/Mozg.App/Core/ModelCatalog.cs.

## Vulkan SDK
- Vulkan SDK is a build-time dependency used to compile the optional llama.cpp Vulkan backend.
- At runtime Mozg uses the Vulkan loader and driver supplied by the user's graphics driver. CPU fallback is available if Vulkan startup fails.
