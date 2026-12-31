# Netkeiba.Scheduler

タスクスケジューラから起動する無人実行のバッチ。週次のモデル更新と、開催日の予想表を Discord webhook へ送る。

## 引数

- `weekly` - STEP1（差分取得とデータ補完、終わったレースの確定の馬連の取得）→ STEP2（差分生成）→ STEP3（再学習）を順に実行し、完了時は割安度モデルの検証の改善（直近 1 年で、市場だけの予想より対数損失がどれだけ小さいか。STEP2 で生成に失敗したレースがあればその件数も）を、失敗時は失敗した STEP と例外メッセージを Discord へ送る。失敗の復旧は WPF から手動で再実行する。
- `raceday` - 当日が非開催日なら何も送らず終了する。開催日なら各レースの発走 60・30・20・15 分前の単勝・複勝を DB（`t_odds_point`）に残し、10 分前にそのレースを予想して予想表画像を送り、最終レース後に終了する。残したオッズは予想と weekly の学習に使う。取れなかった時点は、後から netkeiba では取り直せない。
- `predict <raceid...>` - 指定レースを今すぐ予想して送る。画像と送信の確認や手動の再送に使う。

## 配備とタスク登録

1. `_Tools\Netkeiba\lib\app-setting.json` の `DiscordWebhookUrl` に送信先の webhook URL を書く（WPF を閉じてから書く）。空のままだと何も処理せず終了コード 1 で終わる。
2. `_Apps\deploy.ps1` を実行する。`_Tools\Netkeiba\scheduler\` へ配備される。
3. `_Scheduler\register-tasks.ps1` を実行する。`Netkeiba weekly`（毎週金曜 20:00）と `Netkeiba raceday`（毎日 8:00）が登録される。時刻を変えるときはこのスクリプトを直して再実行する。

ログは WPF と同じ `_Tools\Netkeiba\log\yyyy-MM-dd.log` に出る。

## 運用上の注意

- weekly 実行中と raceday 実行中に WPF の STEP1〜3 を実行しない。同じ DB と `model\Value.json` を書くため。WPF の STEP4 は raceday 実行中も使ってよい。
- PC のスリープを無効にしておく。タスクで自動起床した PC は約 2 分で再スリープし、10 分前の送信が欠ける。
- 実行時刻にユーザーがログオンしていること。タスクはログオン中のみ実行で登録される。
- weekly の失敗を raceday 起動後に WPF で直したら、raceday タスクを再実行する。raceday は起動時の `model\Value.json` を使い続ける。
- 割安買いは予想した時点のオッズで決まるので、発走 10 分前の画像と、その後に WPF で開いた結果とで変わることがある。検証した買い方に近いのは発走前の判定の方である。
- 画像の下の表は、馬連の割安度が線以上の組の全部で、点数に上限は無い。馬連のオッズが 1 組でも取れなかったレースと障害レースは「馬連 対象外」になる。
- 年別モデル（`model\ValueFolds.json`）が無いとき、または 1 頭ごとの特徴量か学習条件を変えた後の weekly は、STEP3 が約 1 時間長くかかる。途中で止まっても、次の STEP3 は済んだ年の続きから始まる。作り直しが要る条件は `_Core/CLAUDE.md` にある。
- 発走 10 分前より早く予想しない。まだ取っていない時点のオッズの列が欠け、10 分前から確定までで学習した変化の予想も合わなくなるので、割安度がずれる。
- 割安買いの線は `ValueLine`、行をグレーにする圏外の線は `OutRateLine`、割高の線は `OverpricedLine`、馬連の割安買いの線は `PairValueLine` で、どれも `_Tools\Netkeiba\lib\app-setting.json` で変える（WPF を閉じてから書く）。値は起動時に読むので、WPF と raceday を起動し直すまで効かない。
