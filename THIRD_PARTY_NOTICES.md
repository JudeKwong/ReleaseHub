# 第三方组件与来源声明

ReleaseDeck 自身的代码以 MIT 许可证发布，见 [LICENSE](LICENSE)。

## LiquidGlass（WPF 材质库）— MIT

- 位置：`third_party/LiquidGlass/`
- 来源：Skill `liquid-glass` 随包的 `assets/wpf/src/LiquidGlass/`（JudeKwong / WinIslands contributors）
- 上游：<https://github.com/JudeKwong/Liquid-Glass-Skill>
- 许可全文：`third_party/LiquidGlass/LICENSE-MIT.txt`
- 说明：ReleaseDeck 仅将目标框架从 `net10.0-windows10.0.19041.0` 调整为 `net8.0-windows10.0.19041.0`；材质合成、参数映射和自检哈希未改动。

该库的材质数学移植自 **Atrium Desktop**（MIT）：

> Atrium Desktop — <https://github.com/wynter-yaxley/atrium-desktop>  
> Copyright (c) Atrium Desktop contributors  
> License: MIT

更完整的来源、对应文件与差异说明见 `third_party/LiquidGlass/NOTICE.md`。原样保留了上游的 NOTICE 与 MIT 文本。

## 其他

- ReleaseDeck 不引用第三方 NuGet 运行库、图标库或遥测 SDK。
- 应用图标由本仓库 `tools/make_icon.py` 使用 Pillow 绘制并导出，属于本项目资产。
- 原型阶段参考了 WinIslands / LiquidWidget 的界面质感与 Liquid Glass Skill 的接入约束；没有复制这两个项目的业务代码。
