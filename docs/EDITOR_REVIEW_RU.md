# Сравнение вкладок Simply Localize

[Руководство](../README_RU.md) · [Интерактивная галерея для локального просмотра](editor-review.html)

Снимки сделаны в Unity 6000.0.62f1 на Windows. Справа обновлённый редактор. Над каждым снимком слева указан коммит, с которым сравнивается этот экран. Содержание проекта и размер окна в каждой паре одинаковы. В таблицах показан размер 700 × 550. Под каждой парой доступны снимки 1000 × 708.

## 1. Coverage

Канал и набор относятся только к Overview. Поэтому выбор режима стоит выше этих полей. В Translations и Tools оба режима используют общие настройки.

| До · `7242571` | После |
| --- | --- |
| [![Coverage до](images/editor-review/coverage-narrow-before.png)](images/editor-review/coverage-narrow-before.png) | [![Coverage после](images/editor-review/coverage-narrow-after.png)](images/editor-review/coverage-narrow-after.png) |

[До · 1000 × 708](images/editor-review/coverage-before.png) · [После · 1000 × 708](images/editor-review/coverage-after.png)

## 2. Coverage · ассеты

В Overview выбран тип Assets. При возврате из C# Usages сохраняются канал, набор и фильтры по типу данных и языку.

| До · `7242571` | После |
| --- | --- |
| [![Coverage · ассеты до](images/editor-review/fallback-narrow-before.png)](images/editor-review/fallback-narrow-before.png) | [![Coverage · ассеты после](images/editor-review/fallback-narrow-after.png)](images/editor-review/fallback-narrow-after.png) |

[До · 1000 × 708](images/editor-review/fallback-before.png) · [После · 1000 × 708](images/editor-review/fallback-after.png)

## 3. Auto Localize

Настройки поиска собраны на тёмной подложке. Вверху видны язык новых записей, набор и кнопка Scan for text.

| До · `5c6645b` | После |
| --- | --- |
| [![Auto Localize до](images/editor-review/auto-narrow-before.png)](images/editor-review/auto-narrow-before.png) | [![Auto Localize после](images/editor-review/auto-narrow-after.png)](images/editor-review/auto-narrow-after.png) |

[До · 1000 × 708](images/editor-review/auto-before.png) · [После · 1000 × 708](images/editor-review/auto-after.png)

## 4. Auto Localize · результаты

После сканирования ключи открываются в отдельной карточке. Выбор строк и Preview changes находятся над списком. Повторный поиск остаётся доступен.

| До · `5c6645b` | После |
| --- | --- |
| [![Auto Localize · результаты до](images/editor-review/scan-narrow-before.png)](images/editor-review/scan-narrow-before.png) | [![Auto Localize · результаты после](images/editor-review/scan-narrow-after.png)](images/editor-review/scan-narrow-after.png) |

[До · 1000 × 708](images/editor-review/scan-before.png) · [После · 1000 × 708](images/editor-review/scan-after.png)

## 5. Tools · Google Sheets

В Tools активная подвкладка выделена так же, как в Translations и Coverage. Синяя кнопка подключения остаётся на месте.

| До · `367cdfd` | После |
| --- | --- |
| [![Tools · Google Sheets до](images/editor-review/sheets-narrow-before.png)](images/editor-review/sheets-narrow-before.png) | [![Tools · Google Sheets после](images/editor-review/sheets-narrow-after.png)](images/editor-review/sheets-narrow-after.png) |

[До · 1000 × 708](images/editor-review/sheets-before.png) · [После · 1000 × 708](images/editor-review/sheets-after.png)

## 6. Coverage · C# Usages

Поиск по C# охватывает весь проект. Переключатель режимов остаётся на месте, а строку выбора канала и набора заменяет рабочая область поиска.

| До · `7242571` | После |
| --- | --- |
| [![Coverage · C# Usages до](images/editor-review/usages-narrow-before.png)](images/editor-review/usages-narrow-before.png) | [![Coverage · C# Usages после](images/editor-review/usages-narrow-after.png)](images/editor-review/usages-narrow-after.png) |

[До · 1000 × 708](images/editor-review/usages-before.png) · [После · 1000 × 708](images/editor-review/usages-after.png)

## 7. Tools · CSV

Активная подвкладка CSV выделена полужирным шрифтом и синей линией. Импорт начинается с предпросмотра.

| До · `367cdfd` | После |
| --- | --- |
| [![Tools · CSV до](images/editor-review/csv-narrow-before.png)](images/editor-review/csv-narrow-before.png) | [![Tools · CSV после](images/editor-review/csv-narrow-after.png)](images/editor-review/csv-narrow-after.png) |

[До · 1000 × 708](images/editor-review/csv-before.png) · [После · 1000 × 708](images/editor-review/csv-after.png)

## 8. CSV · предпросмотр

При прокрутке длинного предпросмотра строка Google Sheets и CSV остаётся над списком. Число на кнопке учитывает скрытые фильтром изменения.

| До · `367cdfd` | После |
| --- | --- |
| [![CSV · предпросмотр до](images/editor-review/preview-narrow-before.png)](images/editor-review/preview-narrow-before.png) | [![CSV · предпросмотр после](images/editor-review/preview-narrow-after.png)](images/editor-review/preview-narrow-after.png) |

[До · 1000 × 708](images/editor-review/preview-before.png) · [После · 1000 × 708](images/editor-review/preview-after.png)

## 9. Diagnostics

У счётчиков те же размеры и отступы, что в Coverage. Под ними видно, как начать отслеживание ресурсов. После этой проверки экран переехал в **Diagnostics → Resources**. В [Entry lookup](../README_RU.md#таб-diagnostics) можно отдельно проверить ключ. Канал и набор видны только в этом режиме.

| До · `5c6645b` | После |
| --- | --- |
| [![Diagnostics до](images/editor-review/diagnostics-narrow-before.png)](images/editor-review/diagnostics-narrow-before.png) | [![Diagnostics после](images/editor-review/diagnostics-narrow-after.png)](images/editor-review/diagnostics-narrow-after.png) |

[До · 1000 × 708](images/editor-review/diagnostics-before.png) · [После · 1000 × 708](images/editor-review/diagnostics-after.png)

## 10. Languages

Выбор основных языков и кнопка добавления относятся ко всему списку. Подложка выделяет каждый язык и его настройки.

| До · `a032627` | После |
| --- | --- |
| [![Languages до](images/editor-review/languages-narrow-before.png)](images/editor-review/languages-narrow-before.png) | [![Languages после](images/editor-review/languages-narrow-after.png)](images/editor-review/languages-narrow-after.png) |

[До · 1000 × 708](images/editor-review/languages-before.png) · [После · 1000 × 708](images/editor-review/languages-after.png)

## 11. Appearance

Язык и действие для создания профиля расположены прямо на странице. Существующий профиль можно подключить ниже.

| До · `a032627` | После |
| --- | --- |
| [![Appearance до](images/editor-review/appearance-narrow-before.png)](images/editor-review/appearance-narrow-before.png) | [![Appearance после](images/editor-review/appearance-narrow-after.png)](images/editor-review/appearance-narrow-after.png) |

[До · 1000 × 708](images/editor-review/appearance-before.png) · [После · 1000 × 708](images/editor-review/appearance-after.png)

## 12. Appearance · профиль

Выбор языка и источника задаёт контекст для всех четырёх групп настроек. Фон отделяет группы друг от друга.

| До · `a032627` | После |
| --- | --- |
| [![Appearance · профиль до](images/editor-review/profile-narrow-before.png)](images/editor-review/profile-narrow-before.png) | [![Appearance · профиль после](images/editor-review/profile-narrow-after.png)](images/editor-review/profile-narrow-after.png) |

[До · 1000 × 708](images/editor-review/profile-before.png) · [После · 1000 × 708](images/editor-review/profile-after.png)

## 13. Translations · текст

У карточек языков и нижней панели те же отступы, что в редакторе ассетов. Сохранение и отмена остаются на экране при прокрутке.

| До · `5c6645b` | После |
| --- | --- |
| [![Translations · текст до](images/editor-review/translations-narrow-before.png)](images/editor-review/translations-narrow-before.png) | [![Translations · текст после](images/editor-review/translations-narrow-after.png)](images/editor-review/translations-narrow-after.png) |

[До · 1000 × 708](images/editor-review/translations-before.png) · [После · 1000 × 708](images/editor-review/translations-after.png)

## 14. Assets · первый ключ

Поле первого ключа и подсказка используют всю ширину рабочей области. После создания записи поле переходит под список ключей.

| До · `a032627` | После |
| --- | --- |
| [![Assets · первый ключ до](images/editor-review/assets-narrow-before.png)](images/editor-review/assets-narrow-before.png) | [![Assets · первый ключ после](images/editor-review/assets-narrow-after.png)](images/editor-review/assets-narrow-after.png) |

[До · 1000 × 708](images/editor-review/assets-before.png) · [После · 1000 × 708](images/editor-review/assets-after.png)

## 15. Assets · предпросмотр

Назначение ассета, резервное значение и предпросмотр каждого языка собраны на одной подложке.

| До · `5c6645b` | После |
| --- | --- |
| [![Assets · предпросмотр до](images/editor-review/assetdata-narrow-before.png)](images/editor-review/assetdata-narrow-before.png) | [![Assets · предпросмотр после](images/editor-review/assetdata-narrow-after.png)](images/editor-review/assetdata-narrow-after.png) |

[До · 1000 × 708](images/editor-review/assetdata-before.png) · [После · 1000 × 708](images/editor-review/assetdata-after.png)

## 16. Sources

Выбор способа загрузки, подключение и поиск относятся ко всему набору. У каждого языка остаётся отдельная карточка с файлами и действиями.

| До · `a032627` | После |
| --- | --- |
| [![Sources до](images/editor-review/sources-narrow-before.png)](images/editor-review/sources-narrow-before.png) | [![Sources после](images/editor-review/sources-narrow-after.png)](images/editor-review/sources-narrow-after.png) |

[До · 1000 × 708](images/editor-review/sources-before.png) · [После · 1000 × 708](images/editor-review/sources-after.png)

## 17. Settings

У первой карточки теперь тот же отступ от вкладок, что и на других экранах. Раскладка самой формы языковых пакетов сохранена.

| До · `5c6645b` | После |
| --- | --- |
| [![Settings до](images/editor-review/settings-narrow-before.png)](images/editor-review/settings-narrow-before.png) | [![Settings после](images/editor-review/settings-narrow-after.png)](images/editor-review/settings-narrow-after.png) |

[До · 1000 × 708](images/editor-review/settings-before.png) · [После · 1000 × 708](images/editor-review/settings-after.png)

## 18. Setup

После выбора языков основное действие — Create localization. Дополнительный язык можно добавить в заголовке блока Languages.

| До · `5c6645b` | После |
| --- | --- |
| [![Setup до](images/editor-review/setup-narrow-before.png)](images/editor-review/setup-narrow-before.png) | [![Setup после](images/editor-review/setup-narrow-after.png)](images/editor-review/setup-narrow-after.png) |

[До · 1000 × 708](images/editor-review/setup-before.png) · [После · 1000 × 708](images/editor-review/setup-after.png)
