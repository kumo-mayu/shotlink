---
name: app-check
description: ShotLink のアプリを作業用の保存先で起動し、写真の見張り・QR の読み取り・通知・設定の窓を確かめる手順。アプリを起動して確かめる時、通知や見た目を変えた時に使う。
---

# アプリを起動して確かめる

1. 作業用フォルダ（scratchpad）に保存先と見張るフォルダを作り、保存先に `settings.json` を置く。
   **`"watchVrchat": false`** にして、本物の `Pictures\VRChat` を見張らない：
   `{ "watchVrchat": false, "extraFolders": [ { "path": "<作業用>\\watched", "includeSubfolders": true } ] }`
2. `SHOTLINK_HOME` にその保存先を入れて `ShotLink.App\bin\Debug\net10.0-windows10.0.17763.0\ShotLink.exe` を起動する。
   `SHOTLINK_HOME` があると、通知の登録は `KumoMayu.ShotLink.Dev` になり、Windows の起動時の登録には触れない
3. 素材は `dotnet run -c Release --project tools/QrBench -- --dump <作業用>\fixtures` で作り（RGBA の PNG と 8K）、
   別のフォルダに写してから `watched` へ**移動**する。
   右クリックのメニューから読む流れは、同じ `SHOTLINK_HOME` で `ShotLink.exe --read "<作業用>\fixtures\<画像>"` を起こして確かめる
   （動いていない時・動いている時の両方。レジストリへの登録は開発用の起動では書かないので、実際の右クリックはユーザーに頼む）
4. 確かめは `<保存先>\Logs\<日付>.log`（写真・QR・メモリの行）と `history.json`。設定の窓は `PrintWindow` で撮って見る
5. **通知をクリックする確かめは人にしかできない。**ユーザーが席にいるときに、何を押すかを並べて頼む。
   クリック以外（通知が出たか・何件残ったか・置き換わったか）は自分で確かめ、人に頼まない。
   通知センターに残っている通知は、Windows PowerShell 5.1 から
   `[Windows.UI.Notifications.ToastNotificationManager]::History.GetHistory('KumoMayu.ShotLink.Dev')` で、Tag と中身まで読める
   （件数だけを数えると取り違えたことがある。中身まで出して見る）
6. **確かめの間は ShotLink を起動したままにする。**止まっている間に開発用の通知をクリックされると、Windows は
   `SHOTLINK_HOME` を付けずに exe を起こすので、本番の保存先と本番の登録の名前で動いてしまう。
   終えるときは、開発用の通知を消してから止める（`ToastNotificationManager.History.Clear('KumoMayu.ShotLink.Dev')`）
7. 通知の見本の中身は、例示用のドメイン（example.com など）だけにする。本体はクリックで本当にブラウザを開く
