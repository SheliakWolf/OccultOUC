# OccultOUC 掩星测光工作台

OccultOUC 在 Windows x64 上离线分析 FITS 观测序列。拍摄时可以监视新增曝光，在独立置顶窗口里查看目标光变。拍摄结束后可以回放序列、检查比较星并导出测光表和报告。工作台也支持单帧星场识别和卫星互掩测光。

## 从源码构建

安装 Visual Studio 2022 或其 Build Tools，选择“使用 C++ 的桌面开发”和 Windows SDK。桌面界面使用 Windows 自带的 64 位 .NET Framework 4.x C# 编译器。打开 **x64 Native Tools Command Prompt for VS 2022**，在仓库根目录依次运行：

```bat
src\native\build.cmd
src\native\build-astro.cmd
src\desktop\build.cmd
OccultOUC.exe
```

三个脚本在根目录生成测光库 `OccultPhotometry.dll`、天文计算库 `OccultAstro.dll` 和桌面程序 `OccultOUC.exe`。启动程序时请将两个 DLL 与该程序放在同一目录。观测流程和命令行参数见[使用说明](使用说明.txt)。

## 星表和观测数据

仓库提供源码。按像素指定目标时可以使用自己的 FITS 序列。要按天区匹配星表或按小行星编号计算位置，请在程序旁配置与此版本匹配的 `data` 目录。已有 r12 完整版的用户可以直接复制其中的 `data`。

也可以使用自己的星表输入重建数据。以下命令在命令提示符中运行，两个输出目录在相应命令运行前须尚未创建：

```bat
start "" /wait OccultOUC.exe --build-catalog "apass-source.zip" "MPCORB.DAT" "data"
start "" /wait OccultOUC.exe --build-gaia "catalog_grappa3e" "data\gaia"
```

第一条命令需要 Tycho 格式的 APASS 分区 ZIP（每条记录 22 字节，条目如 `de_N011/ra_093`）和解压后的 MPCORB.DAT。第二条为可选步骤，需要 Tycho 格式的 Gaia EDR3 十字节分区目录。文件格式和来源见[使用说明](使用说明.txt)及 [Gaia 索引说明](notices/Gaia-EDR3.txt)。

## 验证构建

在根目录运行以下三个回归测试。它们使用本次构建的程序和合成数据，无需下载观测序列。

```bat
tests\runtime.cmd
tests\curve.cmd
tests\gaia.cmd
```

完整的 `tests\run.cmd` 另需 r12 的 `sample` 和 `data` 目录。`tests\mutual.cmd` 接受互掩标记 JSON 和测试输出目录作为前两个参数，并读取该配置引用的观测序列。

## 许可证

OccultOUC 自有代码及文档采用 **PolyForm Noncommercial License 1.0.0**。该协议允许为许可目的使用、修改和分发，无须公开自己的修改。再分发时须传递协议全文或官方链接，并保留适用的 Required Notice。协议范围以 [LICENSE](LICENSE) 为准。

第三方材料保留各自的许可和版权声明。SEP 含 LGPL-3.0-or-later 代码，ERFA 及 SciPy 的 DOP853 系数表使用各自的 BSD 条款。SEP 可以修改，并通过上述构建命令重新链接天文计算库；允许为调试此类修改而进行逆向工程。第三方代码的复制、修改和再分发权利依其原协议。详见[组件来源](src/native/vendor/ORIGIN.txt)、[SEP 许可证](src/native/vendor/sep/licenses)、[ERFA 许可证](src/native/vendor/erfa/LICENSE)及 [SciPy 声明](notices/scipy-DOP853.txt)。
