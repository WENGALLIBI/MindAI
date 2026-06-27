# MindAI — безопасная версия для GitHub

В этой версии из проекта удалены настоящие секреты Google OAuth, строка подключения к облачной базе и локальные файлы БД.
Проект можно выкладывать в GitHub, если проверка `security_check_before_github.ps1` проходит без ошибок.

## Где теперь лежат настоящие конфиги

Настоящие файлы создаются и читаются из папки пользователя Windows:

```text
%LOCALAPPDATA%\MindAI
```

То есть обычно:

```text
C:\Users\ИМЯ_ПОЛЬЗОВАТЕЛЯ\AppData\Local\MindAI
```

Туда нужно положить:

```text
google_oauth.json
mindai_config.json
```

Эти файлы не должны лежать в папке проекта и не должны попадать в GitHub.

## Быстрая настройка Google и БД

Запусти PowerShell в папке проекта:

```powershell
.\setup_local_secrets.ps1
```

Скрипт спросит:

- Google OAuth Client ID;
- Google Project ID;
- Google OAuth Client Secret;
- строку подключения к облачной SQL-базе.

После этого программа сможет входить через Google и подключаться к облачной базе, но секреты останутся вне проекта.

## Перед загрузкой в GitHub

Запусти:

```powershell
.\security_check_before_github.ps1
```

Или создай чистую папку автоматически:

```bat
make_github_clean_copy.bat
```

В GitHub загружай папку `MindAI_GitHub_CLEAN`.

## Что нельзя выкладывать в GitHub

```text
google_oauth.json
mindai_config.json
client_secret*.json
*.mdf
*.ldf
*.bak
bin/
obj/
.vs/
publish/
```

## Почему Google-вход может не работать

Если программа пишет, что не найден `google_oauth.json`, значит настоящий OAuth-файл не создан в `%LOCALAPPDATA%\MindAI`.
Запусти `setup_local_secrets.ps1` или создай файл вручную по примеру `google_oauth.example.json`.

OAuth Client должен быть типа **Desktop app**.

## Исправление V3

Файл `make_github_clean_copy.bat` теперь запускает проверку безопасности именно внутри папки `MindAI_GitHub_CLEAN`, а не в исходной папке проекта. Ложные срабатывания на строки-шаблоны `YOUR_PASSWORD`, `PASTE_CLIENT_SECRET_HERE` и имена переменных в коде убраны. Файлы `*.bak` не копируются.
