# 交通标线画家 / Traffic Marking Painter

独立 Cities: Skylines II 纯外观路口、环岛与道路精细画线模组（零 Harmony 补丁，不修改行车寻路与车道路权，外置 JSON 存档绝不污染原版存档）。

## 封面与展示素材
- 封面海报：[TrafficMarkingPainter_Cover.jpg](Assets/Cover/TrafficMarkingPainter_Cover.jpg)
- 游戏实拍（复杂路口导流岛与网格填充）：[TrafficMarkingPainter_InGame_1.jpg](Assets/Cover/TrafficMarkingPainter_InGame_1.jpg)
- 游戏实拍（滨海首都高彩色高架匝道）：[TrafficMarkingPainter_InGame_2.jpg](Assets/Cover/TrafficMarkingPainter_InGame_2.jpg)
- 效果对比展示图：[TrafficMarkingPainter_Showcase.jpg](Assets/Cover/TrafficMarkingPainter_Showcase.jpg)

## 核心能力
- **全区域覆盖**：支持十字/T字交叉路口、原版单节点环岛、多节点大环岛、变宽/Node Controller 拉伸过渡节点，以及普通路段与连续高架桥。
- **精确锚点 + C¹ Bezier 连线与钢笔塑形**：自动对齐原版路面标线与车行道边界；支持连续跨段跟线涂装、独立分离拖拽端点、横向偏移与两头独立渐变宽度。
- **CAD 剪切删除 (TRIM / BREAK) 与交点分段换线**：按全部可见交点精准切断多余线段，支持栏选划过连切与自由打断，绝不破坏已填好的导流岛。
- **弧边闭合面域 + 自由多边形填充**：基于平面半边拓扑（DCEL）自动识别最小封闭区，并支持自由手点补填缺口；提供斜纹导流、V 型导流、纯色铺装与网格禁停。
- **首都高与全套路面标线**：内置湾岸蓝块、珊瑚红块、砖橙白边 `>`、曲边斜纹路肩、减速鱼骨线、震荡条、鲨鱼齿让行、斑马线、3D 矮路缘，以及 CS2 原版风格弯曲箭头与系统 TrueType 矢量文字。
- **多语言本地化（参照 CS2-TrafficToolbox）**：内置全部 12 种 CS2 官方语言（简中 / 繁中 / 英语 / 日语 / 韩语 / 德语 / 法语 / 西班牙语 / 意大利语 / 葡萄牙语 / 波兰语 / 俄语），实时跟随游戏语言切换，并支持在 `ModsSettings/JunctionMarkings/lang/` 中导出模板与自定义覆盖。
- **零污染外置存档**：自动保存在 `ModsData/JunctionMarkings/Saves/<CityId>/<SaveId>.json`，支持单路口 JSON 导入/导出与一键恢复原版标线。

## 构建与安装
```powershell
# 编译（带官方后处理）
.\Build.ps1 -PostProcess

# 运行纯几何与拓扑单元测试
dotnet run --project .\Tests\JunctionMarkings.Tests.csproj

# 安装到 CS2 本地 Mods 目录
.\Install.ps1
```
