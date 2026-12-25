# VRCProjectSetup

GitHub で Unity プロジェクトを共同制作するための Windows 用セットアップウィザードです。参加者が GitHub アカウントを用意するところから、Git、SSH、リポジトリの取得、VRChat Creator Companion（VCC）への登録、Unity での起動確認まで、8 段階で進めます。VRChat 公式の製品ではありません。

[公開版を入手](https://github.com/natane-abura/VRCProjectSetup/releases) · [管理者向けの設定例](sample/Example.vrcsetup) · [Code signing policy](#code-signing-policy)

## 参加する

1. Windows x64 と .NET Framework 4.8 を用意します。リリースで公開している SHA-256 と EXE を照合してください。初回リリースの EXE は未署名です。警告が出た場合や配布元が不明な場合は実行を止め、管理者に確認してください。
2. 管理者から設定ファイル（拡張子 `.vrcsetup`）を受け取ります。ZIP を受け取った場合は、すべて展開してから EXE を起動してください。
3. ファイルを EXE にドロップした場合はその設定を優先します。それ以外は EXE の隣、次に Windows の「ダウンロード」直下を探します。移動済みのダウンロードフォルダーにも対応します。複数あるときや見つからないときは「設定ファイルを選択」を使ってください。画面へのドロップもできます。
4. 表示された GitHub 所有者・リポジトリ・ブランチを確認します。署名付き設定を初めて使うときは、別の信頼できる経路で管理者から受け取った鍵の SHA-256 指紋を貼り付けます。未署名の場合は取得先を管理者に直接確認してください。**Unity は開いたプロジェクトのコードを実行します。**
5. チェックを入れて進みます。アカウント登録、SSH 公開鍵の登録、招待承認は GitHub 上で本人が行います。Git LFS が必要な場合は、導入と初期設定も確認します。暗号化した既存鍵は利用する SSH のエージェントに登録しておきます。
6. 保存先には空き容量のある短い半角英数字のパスを指定します。取得済みのフォルダーは取得元・ブランチ・Unity 版などが一致した場合に使えます。作業中のファイルを上書きしたり、自動で更新やフック設定をしたりしません。最後に VCC または Unity Hub から指定版で開きます。

参加手順はこの PC のユーザーごとに保存します。同じ設定を読み込むと再開できます。プロジェクト名が同じでも所有者・リポジトリ・ブランチや必要環境が違えば別の進捗になります。リポジトリ名が同じ場合は保存先も分けてください。

## 管理者用

「管理者用　設定を作る」で取得先、Unity 版、VCC と Git LFS の要否を指定し、「設定だけ保存」または「参加者用 ZIP を作る」を選びます。既存の設定は「編集用に読み込む」から開けます。ZIP は起動中の EXE、設定、ライセンス、案内の 4 ファイルだけを収録します。公開リリースには実際の設定や参加者用 ZIP を含めません。

- [見本](sample/Example.vrcsetup) は書式の例です。実際のプロジェクトに置き換えてください。UTF-8 JSON、16 KiB 以内、formatVersion は 1 です。GitHub.com 専用で owner と repository は名前のみを入力します。ブランチには英数字、ハイフン、下線、ピリオド、区切りのスラッシュが使えます。リビジョンは任意の 12 桁の 16 進数、message は任意の案内文です。任意のコマンド、URL、パスは指定できません。
- 作業用の設定はアクセス制限のある場所で管理し、クローン前の参加者に限定して渡します。設定は暗号化されません。秘密鍵、トークン、パスワードを記入しないでください。参加者には別途 GitHub でアクセス権を付与します。
- 設定に署名するときは Windows のユーザー専用の書き出し不可の RSA 鍵を初回の確認後に作成します。指紋を ZIP とは別の経路で伝えてください。リポジトリごとに初回に確認した鍵を記録し、以降は署名の除去・鍵の変更・署名対象の設定変更を拒否します。ブランチ上の将来の変更や EXE はこの署名の対象外です。
- 管理者の PC を変更すると、同じ鍵で再署名できなくなる場合があります。変更を事前に告知し、参加者が管理者本人と新旧の指紋を別経路で確認した上で、該当リポジトリの古い指紋ファイルだけを退避し、初回照合をやり直します。予期しない変更は受け入れないでください。

## プライバシーとシステムへの変更

テレメトリーはありません。設定ファイルの内容を収集するサーバーはありません。設定の探索と表示でアプリが GitHub へ接続することはありません。以下の操作に応じて外部サービスやローカル環境を使用します。

- プロフィール確認で入力名を GitHub API に送信します。SSH 認証、アクセス確認、取得には GitHub と Git を使用します。Git LFS が有効な場合は関連ストレージにも接続します。GitHub の公開ホスト鍵は [公式一覧](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/githubs-ssh-key-fingerprints) と照合します。変更時はアプリの更新を待ってください。
- リンクからブラウザーで公式ページを開きます。インストール確認後に WinGet で Git または VCC を導入できます。VPM がある場合は選択したプロジェクトの追加を依頼できます。Unity で開くとパッケージ取得などが発生します。各サービスの規約も確認してください。[GitHub](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)・[Microsoft](https://privacy.microsoft.com/privacystatement)・[VRChat](https://hello.vrchat.com/privacy)・[Unity](https://unity.com/legal/privacy-policy)
- インストール情報、VCC の登録先、Unity の起動状態を PC 内で読み取ります。進捗にはユーザー名、保存先、SSH 鍵の場所、公開鍵、手順の状態を含みます。データとホスト鍵、確認済みの指紋は `%LOCALAPPDATA%\VRCProjectSetup` に保存します。新規クローンの Git 設定に使用した SSH コマンドを設定します。
- 選択した場合のみパスフレーズなしの SSH 鍵を作成します。共用アカウントでは行わないでください。秘密鍵は共有しないでください。

## 削除方法

アプリを閉じ、EXE と展開したファイルを削除します。進捗と信頼済みの指紋を消す場合のみ上記のデータフォルダーを削除します。クローンは別管理です。未提出の変更を保護してから VCC の一覧から外し、不要なコピーのみ削除します。追加したアプリは Windows の「インストールされているアプリ」から個別に削除できます。

このアプリで SSH 鍵を新規作成した場合は、他で使われていないことを確認し、GitHub の SSH 設定から該当鍵を解除してから `%USERPROFILE%\.ssh\id_ed25519_vrcsetup` とその .pub ファイルを削除します。既存の鍵には触れないでください。設定の署名鍵は Windows の Microsoft Software Key Storage Provider に `VRCProjectSetup.Configuration.v1` として残ります。廃止・移行を終えた場合のみ、当該ユーザーで `certutil -user -csp "Microsoft Software Key Storage Provider" -delkey VRCProjectSetup.Configuration.v1` を実行できます。取り消しはできません。

## ビルドと検査

Windows x64、PowerShell 7、.NET SDK、.NET Framework 4.8 Developer Pack、Git for Windows と OpenSSH を使用します。

```powershell
./Verify.ps1
./Build.ps1 -Test
./Verify.ps1 -Binary
Get-FileHash ./out/VRCProjectSetup.exe -Algorithm SHA256
```

テストは架空の設定、ローカルの Git、テスト専用の一時鍵を使います。VCC や Unity の起動、実際の GitHub アカウントへの接続は行いません。公開前にステージ済みの差分と履歴を目視確認し、検査を実行してください。パターン検査はすべての機密情報を検出できるものではありません。

## Code signing policy

現在の公開版は未署名です。SignPath Foundation の承認を受けた段階で更新します。[署名の運用と申請準備](docs/SignPath.md)

- コミット、変更レビュー、リリース承認担当はリポジトリ所有者の @natane-abura です。外部からの変更は必ずレビューし、署名にはリリースごとの手動承認を必要とします。
- 上記のプライバシー方針を適用します。署名対象は公開ソースからビルドした汎用の VRCProjectSetup.exe だけです。

[MIT License](LICENSE)
