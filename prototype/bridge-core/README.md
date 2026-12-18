# bridge-core（使い捨て）

契約 v1（[spec 05 §5.7](../../docs/spec/05-ui-cli.md)）の、**窓（WPF・WebView2）に依存しない部分だけ**を `net10.0` でビルドする（R-17）。[window-spike](../window-spike/) の `Bridge.cs`・`Contract.cs`・`LegacyHandlers.cs`・`LogLine.cs`・`BridgeTest.cs`・`TsGen.cs` をリンクしている。Linux の CI でも動く形。

```
dotnet run -c Release -- test                       # 契約のテスト 42 件（0 = 全部合格）
dotnet run -c Release -- gen-ts --out <file>        # 登録から TypeScript の型を生成（コミット済みの ui/src/contract.generated.ts と一致するはず）
dotnet run -c Release -- transcript --out <file>    # 本物の出力の記録（画面側の適合テストの入力。進捗の数は実行ごとに揺れる）
```

製品では、この部分が Core/Application に移る想定。
