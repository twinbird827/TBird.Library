# Netkeiba.Core（_Core）

競馬データのモデル・スクレイピングコアライブラリ。

## 開発時の注意

- `OptimizedHorseFeatures.cs`は非常に大きなファイル（50KB超）
- _Appsと_Schedulerの両方から参照される共有ライブラリ
- 割安度モデルの特徴量は、学習（STEP3）も予想も `Models/ValueHistory.cs` が作る。特徴量はここに足し、既存の列の順は変えない（列の順で学習結果が変わる）。足したら STEP3 をやり直す
- 発走前の市場の列（券種間のずれ・オッズの動き・売れ方の形）の式は `Models/ValueMarket.cs` にあり、`ValueRace.Odds` に入れた発走前オッズから作る。学習では `ValueRun.Odds` が確定オッズなので、そこから作らない
- 割安度は「モデルの勝率 ÷ 予想した確定の勝率」で、どちらもレース内で合計 1 に直してから割る。モデルの勝率は、`seed` だけを変えた 3 本（`ValueModel.Models`）の出力（市場の勝率の対数に足す値）の平均を市場の勝率の対数に足し、レース内 softmax にかけて作る。確定の勝率は、STEP3 が一緒に学習する変化の回帰（`ValueModel.Drift`、1 本）で予想する。発走後に開いたレースでは変化を 0 とする
- 馬連の組の割安度モデルの列は `Models/ValuePair.cs` が作り（学習も予想もここを通る）、2 頭の比較の列だけは `ValueHistory.GetHeadToHeads` が作る。モデル（`ValueModel.PairModels` 3 本と、変化の回帰 `ValueModel.PairDrift`）は 1 頭ごとのモデルと同じ `model\Value.json` に入る
- 組の割安度は「組が 1・2 着になる確率 ÷ 予想した確定の馬連の確率」で、どちらもレース内の組で合計 1 に直してから割る。馬連が 1 組でも欠けたレースは組なしになる
- 組の学習の列に使う 1 頭ごとの勝率と割安度は、その年の前年までで学習した年別モデル（`Models/ValueFolds.cs`、`model\ValueFolds.json`）で作る。STEP3 の最終モデルは学習の行を見ているので使わない（予想では最終モデルを使う）。年別モデルは無い年だけ学習する
- 1 頭ごとの列の名前・順か、反復数以外の学習条件を変えると、次の STEP3 が年別モデルを全部作り直し、約 1 時間長くかかる。列名を変えずに列の式か反復数を変えたときと、過去のオッズを取り込んだときは気づけないので、`model\ValueFolds.json` を消してから STEP3 をやり直す
- STEP1/2/3 の本体は `Steps/` にあり、WPF のコマンドと _Scheduler の weekly の両方から呼ばれる
