# Сборка Mozg и проверка комплекта

## Поддерживаемая сборка

Основной способ получить проверенный Windows-комплект — GitHub Actions workflow .github/workflows/build.yml. Он работает на Windows x64 и фиксирует версии нативных компонентов:

- llama.cpp b13504 (commit 53e4a1aa6f88a40e9046d23f43b28e9d6c32b8ee) — официальный Windows x64 CPU runtime, скачанный из GitHub Release и сверенный по SHA-256;
- whisper.cpp v1.9.6 — локальное распознавание речи, собирается из исходников;
- .NET 10 — WPF-приложение, публикуемое как self-contained win-x64;
- собственный MozgCamera.dll — Windows Media Foundation / WIC.

Для модели используется один фиксированный комплект Qwen3-VL-2B-Instruct Q4_K_M + mmproj Q8_0. Аппаратные профили и переключение между Q4/Q8 не используются.

CI проверяет SHA-256 официального llama.cpp runtime, компилирует whisper-cli и MozgCamera из исходников, проверяет CLI-параметры, скачивает зафиксированные веса и сверяет SHA-256. Затем выполняются реальные проверки: транскрипция WAV через Whisper, текстовая генерация Qwen3-VL, мультимодальный запрос с двумя PNG, загрузка/перечисление камеры, сборка .NET-приложения, пробная установка, полное удаление и проверка ZIP.

Модельные веса используются только как временные тестовые файлы в CI и не добавляются в итоговый архив. В самом приложении они скачиваются по нажатию кнопки и сохраняются в %LOCALAPPDATA%\Mozg\Models.

## Локальные требования

Для самостоятельной сборки на Windows x64 нужны:

- .NET 10 SDK;
- Visual Studio Build Tools с компонентом Desktop development with C++;
- CMake 3.22 или новее;
- Git и PowerShell 7.

Отдельно устанавливать Vulkan SDK и графические драйверы для работы модели не нужно. Программа использует CPU-only runtime и не пытается запускать GPU.

Локальная публикация scripts/publish.ps1 ожидает заранее staged native runtime:

- artifacts/native/LlamaRuntime — официальный CPU llama-server.exe и его DLL;
- artifacts/native/SpeechRuntime — whisper-cli.exe и DLL;
- artifacts/native/CameraRuntime — MozgCamera.dll.

После staging runtime:

    dotnet build src/Mozg.App/Mozg.App.csproj -c Release
    ./scripts/publish.ps1 -Runtime win-x64

Скрипт создаёт self-contained папку artifacts/publish и ZIP artifacts/Mozg-win-x64.zip. Модельные веса в архив не включаются.

## Содержимое ZIP

В архиве должны быть:

- Mozg.exe, Install-Mozg.ps1, Uninstall-Mozg.ps1;
- LlamaRuntime/llama-server.exe и CPU-библиотеки без Vulkan backend;
- SpeechRuntime/whisper-cli.exe и библиотеки;
- CameraRuntime/MozgCamera.dll;
- Licenses и тексты лицензий.

В архиве не должно быть GGUF или Whisper model weights. Весовые файлы скачиваются после установки. CI проверяет оба условия перед загрузкой артефакта.
