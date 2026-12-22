MOZG / LOCAL LORA ADAPTERS

Put compatible llama.cpp GGUF LoRA adapter files (*.gguf) in this folder.
Mozg loads every top-level *.gguf file at startup using llama-server --lora.

Compatibility requirements:
- Train against the exact base model: Qwen3-VL-2B-Instruct.
- The adapter must be converted to the GGUF LoRA format supported by the bundled llama.cpp b13504 runtime.
- Do not place a complete base model, a vision projector, a random GGUF model, or a safetensors adapter here.
- Use only adapters that have passed a separate inference test. A mismatched adapter may prevent the local model from starting.

Adapters are additive and consume extra RAM while the model is running. Keep the set small and remove or rename an adapter to disable it. The base model weights are not modified.
