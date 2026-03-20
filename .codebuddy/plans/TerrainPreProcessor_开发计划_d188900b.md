---
name: TerrainPreProcessor 开发计划
overview: 创建 TerrainPreProcessor 项目，整合高度图 SVT 生成、MinMaxErrorMap 计算、SplatMap SVT 生成，输出为单一 .terrain 文件
design:
  styleKeywords:
    - Fluent Design
    - Clean
    - Professional
  fontSystem:
    fontFamily: Segoe UI
    heading:
      size: 18px
      weight: 600
    subheading:
      size: 14px
      weight: 500
    body:
      size: 12px
      weight: 400
  colorSystem:
    primary:
      - "#0078D4"
    background:
      - "#FFFFFF"
      - "#F3F3F3"
    text:
      - "#1A1A1A"
      - "#666666"
    functional:
      - "#107C10"
      - "#D83B01"
todos:
  - id: create-project
    content: 创建 TerrainPreProcessor 项目结构和 csproj 配置文件
    status: completed
  - id: implement-data-models
    content: 实现 TerrainFileHeader、ProcessingConfig、MinMaxErrorMap 数据模型
    status: completed
    dependencies:
      - create-project
  - id: implement-coordinate-mipmap
    content: 实现坐标一致性 mipmap 生成方法 CoordinateConsistentMipmap
    status: completed
    dependencies:
      - create-project
  - id: implement-terrain-processor
    content: 实现 TerrainProcessor 核心服务（整合 MinMaxErrorMap + SVT 生成 + .terrain 打包）
    status: completed
    dependencies:
      - implement-data-models
      - implement-coordinate-mipmap
  - id: implement-ui
    content: 实现主窗口和进度窗口 UI 及 ViewModel
    status: completed
    dependencies:
      - create-project
  - id: integrate-test
    content: 集成测试并验证 .terrain 文件格式正确性
    status: completed
    dependencies:
      - implement-terrain-processor
      - implement-ui
---

## 产品概述

TerrainPreProcessor 是一个地形预处理工具，用于处理高度图和 SplatMap，生成优化的地形数据文件（.terrain 格式）。

## 核心功能

1. **高度图处理**：加载高度图并计算 MinMaxErrorMap（用于地形 LOD 选择）
2. **SVT 生成**：生成高度图的稀疏虚拟纹理，采用坐标一致性的 mipmap 生成方法
3. **SplatMap 处理**（可选）：如果提供 SplatMap 输入，生成其 SVT（保持原始输入格式）
4. **.terrain 文件输出**：将所有数据内嵌到单个 .terrain 文件中，不生成独立的 .vt 文件
5. **参数配置**：UI 中允许用户配置 leafNodeSize、tileSize、padding 等参数

## 关键技术要求

- **坐标一致性 mipmap**：在 TerrainPreProcessor 项目中实现新的 mipmap 生成方法，确保父子层级间的坐标对应关系，不进行滤波混合，保留原始数据精确值
- **严禁更改现有代码库**：VTProcessor、SVTGenerator、HeightmapUtility 等现有项目保持不变，仅引用不修改
- **Terrain SVT Tile 尺寸**：每个 SVT Page（Tile）尺寸为 2^n + 1（不包含 padding），以与 mesh 顶点对应；padding 为额外边缘像素用于接缝处理

## 技术栈

- **框架**：Avalonia UI + .NET 8.0（与现有项目保持一致）
- **图像处理**：SixLabors.ImageSharp 3.1.12
- **MVVM**：CommunityToolkit.Mvvm 8.4.0
- **核心库引用**：VTProcessor（现有核心库）

## 实现方案

### 坐标一致性 Mipmap 生成方法

修改现有的 `GenerateNextMipRoundUp` 方法，确保父子层级间的坐标对应关系：

**核心算法**：

```
对于偶数尺寸 (2n x 2m):
  父层级(x, y) = 子层级(2x, 2y)  // 直接采样偶数位置的像素

对于奇数尺寸 (2n+1 x 2m+1):
  父层级(x, y) = 子层级(2x, 2y)  // 保持坐标对应
  边缘处理：最后一行/列直接复制相邻像素
```

这种方法确保：

- 父层级像素精确对应子层级的采样点
- 不进行滤波混合，保留原始数据精确值
- 坐标变换关系清晰：(parentX, parentY) * 2 = (childX, childY)

### .terrain 文件格式设计

**数据写入顺序**：MinMaxErrorMap → HeightMap SVT → SplatMap SVT（确保 MinMaxErrorMap 数据位于 SVT 数据之前）

```
[TerrainFileHeader]
  - Magic: "TERR" (4 bytes)
  - Version: int (4 bytes)
  - Width/Height: int, int
  - LeafNodeSize: int
  - TileSize: int
  - Padding: int
  - HeightMapMipLevels: int
  - HasSplatMap: bool (1 byte)
  - SplatMapFormat: VTFormat (int, if HasSplatMap)
  - SplatMapMipLevels: int (if HasSplatMap)
  
[MinMaxErrorMap Data]  ← 优先写入
  - LevelCount: int
  - For each level: { Width, Height, float[] data }

[HeightMap SVT Data]
  - VTHeader struct
  - Tile data for each mip level

[SplatMap SVT Data] (optional)
  - VTHeader struct
  - Tile data for each mip level
```

## 核心目录结构

```
e:/WorkSpace/MingTools/
├── TerrainPreProcessor/                    # [NEW] 新项目目录
│   ├── TerrainPreProcessor.csproj          # [NEW] 项目配置文件
│   ├── App.axaml(.cs)                      # [NEW] 应用程序入口
│   ├── Views/
│   │   ├── MainWindow.axaml(.cs)           # [NEW] 主窗口 UI
│   │   └── ProgressWindow.axaml(.cs)       # [NEW] 进度窗口 UI
│   ├── ViewModels/
│   │   ├── MainWindowViewModel.cs          # [NEW] 主窗口 ViewModel
│   │   └── ProgressWindowViewModel.cs      # [NEW] 进度窗口 ViewModel
│   ├── Models/
│   │   ├── TerrainFileHeader.cs            # [NEW] .terrain 文件头结构
│   │   └── ProcessingConfig.cs             # [NEW] 处理配置参数
│   ├── Services/
│   │   ├── TerrainProcessor.cs             # [NEW] 地形处理核心服务
│   │   ├── CoordinateConsistentMipmap.cs   # [NEW] 坐标一致性 mipmap 生成
│   │   └── WindowService.cs                # [NEW] 窗口服务
│   └── MinMaxErrorMap.cs                   # [NEW] 几何误差地图类（从 SVTGenerator 复用）
└── ProjectTools.sln                        # [MODIFY] 添加新项目引用
```

## 实现注意事项

1. **性能优化**：使用 Parallel.For 并行处理 mipmap 生成，复用现有 MinMaxErrorMap 的并行算法
2. **内存管理**：及时释放中间图像资源，使用 using 语句管理 IDisposable 对象
3. **进度报告**：使用 IProgress<T> 报告处理进度，参考 SVTGenerator 的实现模式
4. **错误处理**：验证输入文件格式（高度图必须为 L16，SplatMap 支持多种格式）和参数有效性

## 设计风格

采用与现有项目（SVTGenerator、HeightmapUtility）一致的 Avalonia Fluent 主题，简洁专业的桌面工具风格。

## 主窗口布局

**顶部区域**：标题栏 + 菜单栏
**左侧输入区**：

- 高度图路径选择（必填）
- SplatMap 路径选择（可选）
**中部参数区**：
- leafNodeSize 下拉框（8, 16, 32, 64）
- tileSize 下拉框（129, 257, 513）— Terrain 专用，尺寸为 2^n + 1
- padding 数值输入框（默认 2，额外边缘像素）
**底部输出区**：
- 输出目录选择（可选，默认使用 heightmap 原目录）
- 开始处理按钮
- 取消按钮

## 进度窗口布局

- 进度条（显示百分比）
- 状态文本（显示当前处理阶段）
- 取消按钮

## SubAgent

- **code-explorer**
- Purpose: 在实现过程中探索现有代码库的具体实现细节
- Expected outcome: 获取 VTProcessor、MinMaxErrorMap 等组件的精确实现，确保新代码与现有架构一致