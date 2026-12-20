# Сборка Mozg и проверка комплекта

## Поддерживаемая сборка

Основной способ получить проверенный Windows-комплект — GitHub Actions workflow `.github/workflows/build.yml`. Он работает на Windows x64 и фиксирует версии нативных движков:

- `llama.cpp b13504` (commit `53e4a1aa6f88a40e9046d23f43b28e9d6c32b8ee`) — официальный Windows x64 Vulkan runtime, скачанный из GitHub Release и сверенный по SHA-256;
- `whisper.cpp v1.9.6` — локальное распознавание речи;
- `.NET 10` — WPF-приложение, публикуемое как self-contained win-x64;
- собственный `MozgCamera.dll` — Windows Media Foundation / WIC.

CI проверяет SHA-256 официального llama.cpp runtime, компилирует whisper-cli и MozgCamera из исходников, проверяет CLI-параметры и подготавливает модельные тестовые файлы с SHA-256. Затем выполняются реальные проверки: транскрипция WAV через Whisper, текстовая генерация Qwen3-VL, мультимодальный запрос с двумя PNG (экран и кадр камеры), загрузка/перечисление камеры, сборка .NET-приложения, пробная установка, полное удаление и проверка содержимого ZIP.

Модельные веса используются только как временные тестовые файлы в CI и не добавляются в итоговый архив. В самом приложении они скачиваются по нажатию кнопки и сохраняются в `%LOCALAPPDATA%\Mozg\Models`.

## Локальные требования

Для самостоятельной сборки на Windows x64 нужны:

- .NET 10 SDK;
- Visual Studio Build Tools с компонентом Desktop development with C++;
- CMake 3.22 или новее;
- Git и PowerShell 7.

Vulkan SDK для пользовательской сборки не требуется: workflow использует официальный runtime-пакет b13504.

Локальная публикация `scripts/publish.ps1` намеренно проверяет, что нативные runtime-файлы заранее собраны и помещены в:

- `artifacts/native/LlamaRuntime` — `llama-server.exe`, DLL движка и Vulkan backend;
- `artifacts/native/SpeechRuntime` — `whisper-cli.exe` и DLL;
- `artifacts/native/CameraRuntime` — `MozgCamera.dll`.

После staging runtime можно выполнить:

```powershell
dotnet build src/Mozg.App/Mozg.App.csproj -c Release
./scripts/publish.ps1 -Runtime win-x64
```

Скрипт создаёт self-contained папку `artifacts/publish` и ZIP `artifacts/Mozg-win-x64.zip`. Он не собирает нативные движки самостоятельно: runtime llama.cpp, whisper-cli и MozgCamera должны быть предварительно размещены в указанных папках. Чтобы повторить все нативные и интеграционные проверки без ручного staging, используй GitHub Actions workflow.

## Проверка готового ZIP

В архиве должны быть:

- `Mozg.exe`, `Install-Mozg.ps1`, `Uninstall-Mozg.ps1`;
- `LlamaRuntime/llama-server.exe` и библиотеки движка;
- `SpeechRuntime/whisper-cli.exe` и библиотеки;
- `CameraRuntime/MozgCamera.dll`;
- `Licenses/README.md` и тексты лицензий.

В архиве не должно быть GGUF, Safetensors или Whisper model weights. Весовые файлы скачиваются после установки. CI проверяет оба условия перед загрузкой артефакта.