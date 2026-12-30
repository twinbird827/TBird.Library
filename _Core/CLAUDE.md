# Netkeiba.Core（_Core）

競馬データのモデル・スクレイピングコアライブラリ。

## 開発時の注意

- `OptimizedHorseFeatures.cs`は非常に大きなファイル（50KB超）
- _Appsと_Schedulerの両方から参照される共有ライブラリ
- 割安度モデルの特徴量は、学習（STEP3）も予想も `Models/ValueHistory.cs` が作る。特徴量はここに足し、既存の列の順は変えない（列の順で学習結果が変わる）。足したら STEP3 をやり直す
- 発走前の市場の列（券種間のずれ・オッズの動き・売れ方の形）の式は `Models/ValueMarket.cs` にあり、`ValueRace.Odds` に入れた発走前オッズから作る。学習では `ValueRun.Odds` が確定オッズなので、そこから作らない
- 割安度は「モデルの勝率 ÷ 予想した確定の勝率」で、どちらもレース内で合計 1 に直してから割る。モデルの勝率は、`seed` だけを変えた 3 本（`ValueModel.Models`）の出力（市場の勝率の対数に足す値）の平均を市場の勝率の対数に足し、レース内 softmax にかけて作る。確定の勝率は、STEP3 が一緒に学習する変化の回帰（`ValueModel.Drift`、1 本）で予想する。発走後に開いたレースでは変化を 0 とする
- STEP1/2/3 の本体は `Steps/` にあり、WPF のコマンドと _Scheduler の weekly の両方から呼ばれる
