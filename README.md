# Zancell

Zancell は イヤホンやマウスのバッテリー残量をタスクバーに並べて表示する Windows 11（x64）用アプリです。

**[インストーラーをダウンロード](https://github.com/euglenach/Zancell/releases/latest/download/Zancell.App-win-Setup.exe)** ｜ [ポータブル版（ZIP）](https://github.com/euglenach/Zancell/releases/latest/download/Zancell.App-win-Portable.zip) ｜ [配布ページ](https://github.com/euglenach/Zancell/releases)

![Windows 11 のタスクバーに表示されたヘッドホンの残量 30% とマウスの残量 93%](docs/images/taskbar.png)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/settings-dark.png">
  <img src="docs/images/settings-light.png" width="800" alt="Zancell の設定画面。タスクバーのプレビューにヘッドホンの残量 30% とマウスの残量 93% が並んでいる">
</picture>

## 使い方

`Zancell.App-win-Setup.exe` を実行してインストールしてください。ポータブル版は ZIP をすべて展開し、`Zancell.exe` を起動してください。

起動すると、接続中の対応機器の残量がタスクバーに表示されます。

- 機器のアイコンや残量（数字・%）を左クリックすると、その機器の設定が開きます。アイコンや色、表示順を変更できます。
- 残量か通知領域の **Zancell** アイコンを右クリックし、**設定 → 一般** でタスクバーの残量表示をオン・オフできます。
- 表示をオフにしたときやタスクバーに空きがないときも、通知領域の **Zancell** アイコンを左クリックすると残量の一覧が開きます。
- 更新は残量を右クリックして **アプリ更新** から確認できます。**今すぐ更新** を選ぶと Zancell が再起動します。
- アプリを終了するには、通知領域のアイコンを右クリックして **終了** を選びます。

## ライセンス

Zancell には [MIT ライセンス](LICENSE) が適用されます。[同梱ライブラリの著作権表示とライセンス](THIRD-PARTY-NOTICES.txt) はアプリにも同梱しています。
