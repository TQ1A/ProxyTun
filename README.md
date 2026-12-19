# ProxyTun (Windows)

1. Установите .NET 10 SDK.
2. Скачайте с GitHub (SagerNet/sing-box, релиз windows-amd64, версия 1.12+) файл sing-box.exe
   и положите в папку `core/`. Если в архиве есть wintun.dll — тоже туда.
   (Если при запуске ругается на wintun.dll — скачайте с wintun.net, x64.)
3. Сборка одного exe:
   dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true
   Результат: bin/Release/net10.0-windows/win-x64/publish/ProxyTun.exe
   Папка `core` должна лежать рядом с ProxyTun.exe.
4. Запускайте (запросит права администратора), впишите прокси, нажмите «Подключить».
