# Netkeiba（_Apps）

競馬データ分析WPFデスクトップアプリケーション。

## 処理パイプライン

- `STEP1Command` - netkeiba.comからのデータ収集（Webスクレイピング）
- `STEP1OikiriCommand` - オイキリデータ処理
- `STEP1BikouCommand` - 取込済みの全レースの備考の取り直し（`t_bikou_done` で済んだレースを飛ばすので、止めても続きから再開できる）
- `STEP2Command` - データ前処理
- `STEP3Command` - 割安度モデル（市場の勝率を出発点に固定し、市場の間違いだけを、レースの中でどの馬が勝つかで学ぶ LightGBM）と、発走 10 分前から確定までのオッズの変化を当てる回帰、馬連の組ごとの同じ 2 種類のモデルの学習
- `STEP4*` - 予測結果の表示・分析。単勝オッズを出発点に使うので、発売前のレースは予想できない
- STEP2 と STEP4 は同じ過去走の集計（`PreviousDataSets`）を使うので、画面で排他にしている（`MainViewModel.BeginStep2` / `BeginStep4`）。STEP2 を始めると STEP4 の日付の選択とレースのボタンが消え、日付の選び直しが要る
- 結果の「割安度」は、モデルの勝率 ÷ 予想した確定の市場の勝率（どちらもレース内で合計 1 に直してから割る）。締切までに売れてオッズが下がる分を先に割り引いた値
- 結果の「割安買い」は、割安度 1 位の馬が線（`AppSetting.ValueLine`）以上のときだけその馬を買う判定で、届かなければ見送り、障害レースは対象外。判定は `_Core/Models/RacePrediction.cs` にあり、Discord の画像と共通
- 結果の下の「馬連の割安買い」は、組の割安度（組が 1・2 着になる確率 ÷ 予想した確定の馬連の確率）が線（`AppSetting.PairValueLine`）以上の組を全部、割安度の高い順に並べる。線以上の組が無ければ「馬連 見送り」、馬連が 1 組でも取れないときと障害レースは「馬連 対象外」になる。判定は `_Core/Models/RacePrediction.cs` にあり、Discord の画像と共通
- 結果の行のグレーは、圏外率が `AppSetting.OutRateLine` を超えるか、割安度が `AppSetting.OverpricedLine` を下回る馬（障害レースは付けない）。順位の色はグレーの馬を除いた順位で付く。割安度の列だけは、グレーの馬も入れて線（`AppSetting.ValueLine`）以上の馬の中の順位で付き、赤が割安買いで買う馬になる（障害レースは付けない）。判定は `_Core/Models/RacePrediction.cs` にあり、Discord の画像と共通
- STEP1/2/3 の本体は `_Core/Steps/` にあり、コマンドは確認ダイアログ・進捗表示などの UI だけを持つ

配備は `_Apps/deploy.ps1` を実行して `_Tools\Netkeiba\app\` と `_Tools\Netkeiba\scheduler\` へ出力し、`_Tools\Netkeiba\app\Netkeiba.exe` から起動する（ビルドでは配備しない）。scheduler はタスクスケジューラから起動する。
