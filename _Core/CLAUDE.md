# Netkeiba.Core（_Core）

競馬データのモデル・スクレイピングコアライブラリ。

## 開発時の注意

- `OptimizedHorseFeatures.cs`は非常に大きなファイル（50KB超）
- _Appsと_Schedulerの両方から参照される共有ライブラリ
- 割安度モデルの特徴量は、学習（STEP3）も予想も `Models/ValueHistory.cs` が作る。特徴量はここに足し、既存の列の順は変えない（列の順で学習結果が変わる）。足したら STEP3 をやり直す
- STEP1/2/3 の本体は `Steps/` にあり、WPF のコマンドと _Scheduler の weekly の両方から呼ばれる
