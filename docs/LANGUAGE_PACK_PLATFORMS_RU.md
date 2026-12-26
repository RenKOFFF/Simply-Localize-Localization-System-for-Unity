# Языковые пакеты в готовой игре на разных платформах

[Формат и правила перевода](LANGUAGE_PACKS_RU.md) · [Руководство](../README_RU.md)

На настольном компьютере игрок обычно может скопировать один файл. На телефоне и в браузере удобнее дать ему кнопку **Импортировать перевод**. Возможность игры записывать свои данные ещё не означает, что игрок видит эту папку в файловом менеджере.

## Что предусмотреть до выпуска

1. Включите `config.EnableLanguagePacks` в конфигурации, которая попадёт в сборку. Опубликуйте шаблон именно этой игры. Старая сборка без поддержки пакетов потребует обновления.
2. Для замены строк используйте режим `override`, для нового языка — `add` с названием и резервным языком. Один пакет — один файл UTF-8 вида `pl-community.slang.json`. Проверьте, что шрифты игры покрывают нужные символы. Пакет содержит текст, озвучка и шрифты остаются в поставке игры.
3. Выберите способ ввода. В файловом варианте показывайте путь, возвращённый `LocalizationLanguagePacks.DirectoryPath` в самой игре. Если свой системный диалог возвращает документ, прочитайте его и передайте JSON одним из способов ниже.
4. После инициализации стройте список по `Localization.AvailableLanguages`. Для названия используйте `Localization.Runtime.GetLanguageDisplayName(code)`. Дайте игроку способ убрать пакет и запустить игру со встроенным переводом.

Файловый каталог — `<Application.persistentDataPath>/SimplyLocalize/LanguagePacks`. Игрок кладёт файл прямо в него и перезапускает игру. Для отключения достаточно переместить файл из этой папки при закрытой игре. Если приложение хранит собственную копию, удалять нужно её. Путь может отличаться в Editor и Player. Используйте [фактический путь Unity](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath). [StreamingAssets](https://docs.unity.com/en-us/engine/6000.0/manual/building-and-publishing/streaming-assets) предназначен для поставки файлов в сборке.

## Как передать игре выбранный файл

- **Сохранить до следующего запуска.** Добавьте [Language Pack Importer](../src/SimplyLocalize/Runtime/Components/LanguagePackImporter.cs), назначьте `Config` либо дождитесь инициализации `Localization`. Передайте текст в `ImportJson(json)`. Обработайте `OnInstalled` и `OnError`. Новые данные появятся при следующей инициализации. Метод `LocalizationLanguagePacks.RemoveInstalled(config, code)` удаляет только копию, установленную через API. Файлы, добавленные вручную, остаются в папке.
- **Передать без записи.** Если приложение само хранит переводы или `DirectoryPath` равен `null`, отключите автоматический запуск и передайте все выбранные документы в [LocalizationRuntimeOptions](../src/SimplyLocalize/Runtime/Core/LocalizationRuntimeOptions.cs). Явно переданный список заменяет поиск на диске. Пустой список запускает встроенную локализацию без пользовательских пакетов.

```csharp
var options = new LocalizationRuntimeOptions { LanguagePackJson = new[] { json } };
await Localization.InitializeAsync(config, options: options);
```

## Как импортировать пакет на разных устройствах

Матрица описывает возможности Unity 6.0 и операционных систем. Кнопка выбора файла встроена для Android и WebGL. Для iOS, UWP и гарнитур диалог предоставляет игра или её нативный плагин. В [коде выбора папки](../src/SimplyLocalize/Runtime/Core/LocalizationLanguagePacks.cs) перечислены поддержанные цели сборки. Если для вашей цели папка недоступна, используйте `LanguagePackJson`.

| Платформа | Куда может писать приложение | Как игрок передаёт файл |
| --- | --- | --- |
| Windows Standalone | Как правило, `%USERPROFILE%\AppData\LocalLow\<Company>\<Product>` | Показать путь или открыть папку пакетов в Проводнике. В неё можно скопировать файл. [Пути Windows в Unity](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) |
| macOS Standalone | Обычно в `~/Library/Application Support/`, точная папка зависит от существующих каталогов и контейнера приложения | Для обычной сборки показать путь в Finder. При App Sandbox предложить выбор файла с разрешением на чтение выбранных документов. [Пути macOS](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) · [Apple App Sandbox](https://developer.apple.com/documentation/security/accessing-files-from-the-macos-app-sandbox) |
| Linux Standalone | Обычно `$XDG_CONFIG_HOME/unity3d/<Company>/<Product>` или `~/.config/unity3d/<Company>/<Product>` | Скопировать файл в каталог пакетов под показанным путём. Для изолированной поставки проверить видимость пути на установленной игре. [Пути Linux](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) |
| Android | В собственный каталог приложения, обычно через `getExternalFilesDir`. Он удаляется вместе с приложением. [Хранилище Android](https://developer.android.com/training/data-storage/app-specific) | Игрок выбирает документ, например из «Загрузок». `LanguagePackImporter.PickFile()` вызывает `ACTION_OPEN_DOCUMENT` и читает URI через `ContentResolver.openInputStream`. На Android 11+ этот диалог не даёт выбрать файл внутри `Android/data`. [Storage Access Framework](https://developer.android.com/training/data-storage/shared/documents-files) |
| iOS и iPadOS | В `Documents` внутри контейнера игры. [Путь Unity](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) | Предпочтителен системный выбор одного файла. Для прямого доступа через «Файлы» у обычной игры нужны `UIFileSharingEnabled` и `LSSupportsOpeningDocumentsInPlace`. Это открывает весь `Documents`, включая другие данные в этой папке. [Apple File Provider](https://developer.apple.com/documentation/fileprovider) |
| Web / WebGL | В виртуальное хранилище браузера. Для `persistentDataPath` Unity использует IndexedDB и учитывает каталог URL страницы. [Unity Web](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) | Привязать кнопку к `LanguagePackImporter.PickFile()`. Игрок выбирает файл на устройстве. [Выбор файла в браузере](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Elements/input/file) |
| UWP | В разрешённое приложению хранилище. Для собственного сохранения через WinRT доступен `ApplicationData.Current.LocalFolder`. [Доступ к файлам](https://learn.microsoft.com/en-us/windows/apps/develop/files/file-access-permissions) | На устройстве с диалогом выбора получить `StorageFile` через `FileOpenPicker`, прочитать документ и передать его содержимое игре. [Microsoft FileOpenPicker](https://learn.microsoft.com/en-us/windows/uwp/files/quickstart-using-file-and-folder-pickers) |
| tvOS | Unity возвращает пустой `persistentDataPath`. Обычный каталог пакетов недоступен. [Unity tvOS](https://docs.unity.com/en-us/engine/6000.0/script-reference/unityengine/application/persistentdatapath) | Использовать канал доставки игры с передачей JSON в память. Локальный кеш может очищаться, предусмотрите повторное получение. [Apple о хранилище tvOS](https://developer.apple.com/videos/play/wwdc2023/10256/?time=574) |
| visionOS | Проверить каталог и возможность записи в контейнер на конкретной сборке. Не полагаться на путь iOS. | В нативном интерфейсе можно предложить SwiftUI `fileImporter` для JSON и передать выбранный документ игре. [Пример Apple для visionOS](https://developer.apple.com/documentation/realitykit/manipulating-models-with-realitykit) |
| Meta Quest и другие XR-устройства | Для автономного Android-плеера проверять хранилище приложения. При запуске на ПК действуют правила настольной сборки. | Проверить доступность выбора документов на конкретной гарнитуре. При отсутствии диалога предусмотреть поставщика игры. [Целевые платформы XR](https://docs.unity.com/en-us/engine/6000.0/manual/xr/configuring-project-for/create-projects) |
| Xbox, PlayStation, Nintendo Switch | Доступ к данным и возможности импорта уточняет зарегистрированный разработчик по SDK целевой консоли. [Закрытые платформы Unity](https://unity.com/solutions/console) | Использовать только разрешённый для этой игры способ доставки и хранения. Без подтверждения от платформы не обещать ручную установку. |
| Dedicated Server, Embedded Linux, QNX | Выбрать доступное хранилище среды запуска или передавать JSON из конфигурации развёртывания. [Типы сборок Unity](https://docs.unity.com/en-us/engine/6000.0/manual/platform-specific) | Импорт настраивает оператор. Для локализации интерфейса клиента пакет требуется и на стороне клиента. |

### Android и Minify

В игре привяжите кнопку к `LanguagePackImporter.PickFile()`. [Диалог Android](../src/SimplyLocalize/Runtime/Plugins/Android/LanguagePackPicker.java) запрашивает доступ только к выбранному документу. Если включена минификация R8, сохраните имена класса и интерфейса, которые Unity вызывает через JNI. Добавьте в `Assets/Plugins/Android/proguard-user.txt` и включите Custom Proguard File в настройках публикации Android.

```proguard
-keep class com.renkoff.simplylocalize.LanguagePackPicker { *; }
-keep interface com.renkoff.simplylocalize.LanguagePackPicker$Callback { *; }
```

### Особенности системных диалогов

- Считайте выбранный документ один раз. На Android URI может вести к поставщику документов. На Apple-платформах при работе с защищённым URL из [SwiftUI fileImporter](https://developer.apple.com/documentation/swiftui/view/fileimporter%28ispresented%3Aallowedcontenttypes%3Aoncompletion%3A%29) откройте доступ через `startAccessingSecurityScopedResource()` и освободите его через `stopAccessingSecurityScopedResource()` после чтения.
- Проверяйте размер до загрузки файла в память. Для потока неизвестной длины остановите чтение при превышении лимита. [Читатель пакетов](../src/SimplyLocalize/Runtime/Core/LanguagePackFile.cs) допускает до 2 МиБ на документ. Проверяйте содержимое до замены уже работающей копии. Отмена выбора оставляет текущий перевод без изменений.
- Если корневой путь пуст или каталог недоступен, пропустите поиск по диску. При ошибке сохранения предупредите игрока, что пакет придётся импортировать повторно.

### Особенности браузера

Локальный файл выбирает пользователь. В JavaScript [File API](https://developer.mozilla.org/en-US/docs/Web/HTML/Reference/Elements/input/file) позволяет прочитать его без загрузки на сервер. Установка в браузере создаёт отдельную копию. После правки исходного файла её нужно импортировать заново.

[Компонент импорта](../src/SimplyLocalize/Runtime/Components/LanguagePackImporter.cs) дожидается сохранения в браузере. Метод `InstallAsync` тоже дожидается подтверждения. Если вызываете синхронный `Install` или `RemoveInstalled` напрямую, после изменения выполните `await LocalizationLanguagePacks.FlushAsync()` и обработайте ошибку перед перезапуском. В пакете предусмотрена [явная синхронизация](../src/SimplyLocalize/Runtime/Plugins/WebGL/SimplyLocalizeLanguagePacks.jslib). Unity 6.0 также предоставляет параметр веб-шаблона [autoSyncPersistentDataPath](https://docs.unity.com/en-us/engine/6000.0/manual/platform-specific/webgl/building-distribution/templates/web-templates-build-configuration). Проверьте повторное открытие страницы.

Учитывайте квоты, приватный режим и очистку данных сайта. Сохраните исходный файл у игрока для повторного импорта. При смене домена, порта или каталога размещения проверьте доступность прежнего хранилища. [Хранение данных сайтов и квоты](https://developer.mozilla.org/en-US/docs/Web/API/Storage_API/Storage_quotas_and_eviction_criteria)

## Mono, IL2CPP и проверка сборок

По [матрице Unity 6.0](https://docs.unity.com/en-us/engine/6000.0/manual/programming-environment/scripting-backends/intro) Mono доступен на Windows x86/x64/Arm64, macOS x64/Arm64, Linux x64 и Android Armv7. Для Android Arm64, iOS/iPadOS, tvOS, visionOS, Web и UWP используйте IL2CPP. Доступные варианты зависят от версии редактора и целевой архитектуры. Выбор компилятора сам по себе не предоставляет доступ к файлам. Для внешних интеграций с вызовами через reflection проверьте [ограничения AOT и удаление неиспользуемого кода](https://docs.unity.com/en-us/engine/6000.0/manual/programming-environment/scripting-backends/il2cpp/scripting-restrictions).

Проверяйте в одной и той же сборке три запуска. Сначала убедитесь, что доступны встроенные языки. Затем установите исправление существующего языка и новый частичный перевод. Проверьте резервные строки и независимую озвучку. Наконец отключите оба пакета и убедитесь, что вернулись исходные значения. Для системного импорта дополнительно проверьте отмену, отказ в доступе, повреждённый JSON и повторный запуск без сети.

**Как повторить на Windows.** Из корня репозитория запустите в PowerShell [сценарий проверки](../playgrounds/verification/language-packs/Run.ps1) с путём к редактору. Он создаст временный проект, уникальную папку данных тестовой игры и один Win64 Player с Mono. Все запуски выполняются через `run_isolated.py`. Сценарий сверяет GUID сборки, хеши файлов и результаты трёх запусков. Для Voice проверяется сохранность ссылки на аудиоклип. Звучание не измеряется.

```powershell
& ./playgrounds/verification/language-packs/Run.ps1 -UnityEditor 'D:\Unity\Editors\6000.0.62f1\Editor\Unity.exe'
```

## Что проверено на этой ветке

| Цель | Результат | Граница проверки |
| --- | --- | --- |
| Windows x64, Mono, Unity 6000.0.62f1 | В трёх запусках одного Player проверены установка и удаление двух файлов, выбор польского, правка английского, обе разновидности резервных строк и независимый Voice. GUID и хеши файлов сборки совпали. | Тестовая сцена и аудиоклип без воспроизведения. |
| WebGL, IL2CPP, Unity 6000.0.62f1 | В Chrome на Windows WebGL Player установил и обновил пакет. После перезагрузки страницы прочитал обновлённый перевод из IndexedDB, удалил его и подтвердил отсутствие при следующей загрузке. Проверены `ImportJson` и `PickFile`. | Браузер и хранилище настоящие. При проверке `PickFile` тест подставлял локальный объект `File` и событие выбора. Системное окно выбора и действия пользователя не автоматизировались. |
| Android ARM64, IL2CPP, Unity 6000.3.28f1 | Собран APK. В DEX проверены класс выбора файла и интерфейс обратного вызова, в APK присутствует библиотека ARM64. | Запуск на устройстве, отказ в доступе, смена ориентации и сборка с Minify требуют отдельной проверки. |
| Остальные цели | Сопоставлены документация платформ и способы передачи JSON. | Сборки и запуски на этих устройствах не проводились. |

Для повторения проверки WebGL выберите файл через кнопку в игре, дождитесь `OnInstalled`, перезагрузите страницу на том же адресе и выберите язык. Измените одну строку и импортируйте обновлённый файл с прежним `packId`. После следующей загрузки должна появиться новая строка. Удалите копию через API, дождитесь `FlushAsync()` и обновите страницу ещё раз.
