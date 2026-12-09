# OccultOUC 掩星测光工作台

OccultOUC 在 Windows x64 上离线分析 FITS 观测序列。拍摄时可以监视新增曝光，在独立置顶窗口里查看目标光变。拍摄结束后可以回放序列、检查比较星并导出测光表和报告。工作台也支持单帧星场识别和卫星互掩测光。

恒星掩星测光完成后，点 **填写反馈表** 即可核对本次观测，点 **生成反馈表** 将 Excel 保存到本次结果目录。也可以点 **稍后**，再从 **观测反馈表** 选项卡继续。观测人、台站和设备资料会自动保存。输入「张山 李诗」会填入「Shan Zhang, Shi Li」，英文拼写可以修改。每次观测单独保存填写进度。程序从测光结果带入 UTC 时段、实测帧率和候选接触时刻，并在目标星有可靠坐标时尝试查询 Gaia DR3 编号和 RUWE。

## 预报与观测条件

开拍前在主窗口观测序列旁点 **导入预报**，粘贴 OWC 事件链接或预报文本，或打开 Occult 的 occelmnt XML。多事件 XML 可逐项选择。核对 UTC、目标及持续时间后点 **采用预报**。阴影为预报中心前后各半个持续时间，XML 的中心取地心参考时刻。可保留“反馈表预填星与小行星”选项；已打开的反馈页可点 **带入曲线预报**。主窗口会带入小行星编号，测光开始后将预报保存在本次结果目录的 `prediction.json`。

反馈页的基线 SNR 取事件区间外有效目标帧的净通量 / 孔径噪声中位数；超过 2048 个样本时使用确定性蓄水池抽样。手填的 Bortle 等级按台站纬度、经度缓存。点 **联网补全观测条件** 会按观测中点所在 UTC 小时请求 Open-Meteo；最近七天使用 forecast，较早观测使用 archive。天气为当地网格模型值。可选环境变量 `DARKSKYSITES_API_KEY` 用于在缺少台站缓存时查询模型 Bortle 和 SQM。手工修改或清空的值会保留，导出时可在 B61 查看仍在使用的自动来源。专项回归入口为 `tests/prediction-conditions.cmd`。

实时监视默认在 10 秒没有新图像后结束，界面填 0 或留空可关闭；命令行使用 `--idle-stop 0` 关闭。回放按输入结束。结束后，曲线打开时聚焦首选目标减光，双击可恢复全程。结果 JSON 的 `contact_summary` 和图文报告保存接触、计时误差、弦长及模型比较。投影速度和地心距逐项优先采用预报；缺项按编号用本地 MPCORB 地心星历补算。弦长误差仅传播接触计时误差。待复核减光的弦长是按见掩假设计算的条件值。

衍射拟合假设 550 nm 单色点源和独立直边，使用与方波相同的局部帧和权重，按每帧实际曝光积分。实线显示曝光积分后的衍射模型，虚线显示方波模型。两者均拟合时刻和亮暗水平，正 ΔBIC 偏向衍射。接触采样不足、双阶梯和缺少几何量分别标注。

## SER 视频测光

在恒星掩星页点 **FITS / SER** 选择已录制完成的单个文件。直接开始可做离线测光，勾选回放后开始可按文件顺序读取。曲线页可点击选中帧，读取原视频的 50×50 裁片。SER 通常没有指向或角尺度，已知场中心时可填写赤经、赤纬和角尺度，也可以指定目标像素。输出目录应放在观测目录之外。

支持 SER v3 单色无符号 8 位和 16 位。16 位默认按规范解释头部标志（1 小端，0 大端）；若已知录制软件反写标志，可在手动参数中指定 `little` 或 `big`。彩色或 Bayer 输入会提示不支持。

有时间戳尾表时逐帧保留 100 ns UTC；本工作流按曝光中点解释该时刻。SER 没有实际曝光时长字段，建议填写相机曝光秒数，留空时用给定帧率或开头至多 64 个帧间隔的中位数估计。无尾表时将头部 UTC 或手填的首帧 UTC 作为首帧中点，按给定帧率推算；仅提供曝光时长则假定帧间没有死时间。报告和反馈备注会标明估算来源。可用命令行复现，例如 `OccultOUC.exe D:\obs\capture.ser D:\results --target-pixel 120 85 --ser-exposure 0.018 --ser-fps 50 --report`。专项回归入口为 `tests\ser.cmd`。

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

按像素指定目标时可以使用自己的 FITS 序列。星场匹配和按编号计算小行星位置需要程序旁的 `data` 目录。[v1.0.0 Windows x64 完整包](https://github.com/SheliakWolf/OccultOUC/releases/download/v1.0.0/OccultOUC-v1.0.0-Windows-x64.zip) 已附本地处理好的 APASS（40,062,139 条）、Gaia EDR3 子集（94,446,574 条）和 MPCORB（1,578,358 条轨道）。完整解压后直接运行 `OccultOUC.exe` 即可使用这些索引。以下步骤适用于自行建库或更新数据；发行包中的 `OccultOUC.exe` 就能建库。

**准备输入。** 下表的文件名和目录名与后面的命令一致。

| 输入 | 用途 | 格式和来源 |
| --- | --- | --- |
| `apass-dr9.tsv` | 恒星定位和 V 波段参考星 | 从 VizieR 的 AAVSO APASS DR9 表 `II/336/apass9` 导出制表符分隔文本。依次只选 `RAJ2000`、`DEJ2000`（十进制度）及 `Vmag`（Johnson V），保留列名。缺失 V 星等的行仍可用于定位。[VizieR 星表](https://vizier.cfa.harvard.edu/viz-bin/VizieR-3?-source=II/336/apass9) · [AAVSO 项目与致谢](https://www.aavso.org/apass) |
| `MPCORB.DAT` | 小行星轨道、名称和 H/G 参数 | 下载并解压 MPC 的定宽文本文件，保留文件头、分隔线和记录的列间距。[Minor Planet Center 下载](https://www.minorplanetcenter.net/iau/MPCORB/MPCORB.DAT.gz) |
| `catalog_grappa3e\`（可选） | Gaia 星场匹配 | 解压 Tycho 分发的 Gaia EDR3 十字节分区版，参数指向直接包含 `de_…` 分区的目录。构建器读取从 `de_S054` 至 `de_N089` 各区的 `ra_000` 至 `ra_359` 文件。原始 GRAPPA3E 的 52 字节格式与此输入不兼容。[Gaia 索引说明](notices/Gaia-EDR3.txt) |

**在 Windows PowerShell 或 PowerShell 7 中建库。** 在含有 `OccultOUC.exe` 和两个 DLL 的目录打开 PowerShell。将两个输入文件放在此目录，或将下面引号内的文件名换成实际路径。每个输出目录在运行对应命令前须尚未创建。更新已有星库时，可将下列命令中的 `data` 换成 `data-new`，核验后再启用。

```powershell
$p = Start-Process -FilePath .\OccultOUC.exe -ArgumentList '--build-catalog "apass-dr9.tsv" "MPCORB.DAT" "data"' -NoNewWindow -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "基础星库构建失败，退出码 $($p.ExitCode)" }
```

如已准备 Gaia 输入，可继续运行：

```powershell
$p = Start-Process -FilePath .\OccultOUC.exe -ArgumentList '--build-gaia "catalog_grappa3e" "data\gaia"' -NoNewWindow -Wait -PassThru
if ($p.ExitCode -ne 0) { throw "Gaia 星库构建失败，退出码 $($p.ExitCode)" }
```

**在命令提示符（cmd.exe）中建库。** 使用下列等效命令，第二条为可选步骤。

```bat
start "" /wait OccultOUC.exe --build-catalog "apass-dr9.tsv" "MPCORB.DAT" "data"
start "" /wait OccultOUC.exe --build-gaia "catalog_grappa3e" "data\gaia"
```

**检查结果。** 打开 `data/manifest.json`，确认 `apass_tiles`、`stars`、`orbits` 均大于零，并检查 `skipped_orbits`。基础库包含恒星数据和索引（`sky.bin`、`sky-index.npy`）、轨道和星等（`orbits.bin`、`orbit-hg.bin`）、名称表及 MPC 原始声明。可在 PowerShell 运行 `Get-FileHash .\data\orbits.bin -Algorithm SHA256`，与清单 `files_sha256` 中同名条目对照。

APASS 索引的覆盖范围由实际导出的行决定。VizieR 的示例下载只覆盖一个小天区。全天 DR9 也可使用 SkyMapper 托管的同一份外部表 `ext.apass_dr9`，按 `recno` 分段导出 `raj2000`、`dej2000`、`vmag` 并按上述表头合并。构建后核对 `stars` 是否为 61,176,401。[表结构与记录数](https://skymapper.anu.edu.au/table-browser-standalone/) · [TAP 查询与行数限制](https://skymapper.anu.edu.au/how-to-access/)也可先用小天区走通流程。[下载一份天区 TSV 示例](https://vizier.cfa.harvard.edu/viz-bin/asu-tsv?-source=II/336/apass9&-c=0%200&-c.rm=2&-out=RAJ2000,DEJ2000,Vmag&-out.max=100)。APASS DR9 归属 Henden 等及 AAVSO，数据服务为 CDS/VizieR。涉及星表商用或再分发时应单独确认上游授权范围。[数据使用说明](https://cds.unistra.fr/vizier-org/licences_vizier.html)

若构建了 Gaia 子库，另查 `data/gaia/manifest.json` 中的 `stars`、`tiles`、`sky_sha256` 和 `index_sha256`。子库使用 Gaia G 波段，保留赤纬 −55° 及以北、有效 G 星等在 −5 至 16.5 的记录。更新现有星库时，先构建到新目录，核验后再启用。星表和轨道数据的署名与分发条件以各自来源为准。

## 验证构建

在根目录运行以下回归测试。它们使用本次构建的程序和合成数据，无需下载观测序列。

```bat
tests\runtime.cmd
tests\curve.cmd
tests\gaia.cmd
tests\feedback.cmd
```

完整的 `tests\run.cmd` 另需 r12 的 `sample` 和 `data` 目录。`tests\mutual.cmd` 接受互掩标记 JSON 和测试输出目录作为前两个参数，并读取该配置引用的观测序列。

## 作者与 AI 使用声明

Required Notice: Copyright © 2026 Sheliak Wolf 和中国海洋大学行远天文台。

OccultOUC 的项目自有代码主要使用 OpenAI 的 GPT 6.2 Astra 编写。随仓库提供的第三方代码及系数表保留上游作者署名，具体来源见[组件来源说明](src/native/vendor/ORIGIN.txt)。

## 许可证

OccultOUC 自有代码及文档采用 **PolyForm Noncommercial License 1.0.0**。该协议允许为许可目的使用、修改和分发，无须公开自己的修改。再分发时须传递协议全文或官方链接，并保留适用的 Required Notice。协议范围以 [LICENSE](LICENSE) 为准。

| 第三方材料 | 适用许可 |
| --- | --- |
| SEP 1.4.1 的 `analyse.c`、`aperture.c`、`background.c`、`convolve.c`、`deblend.c`、`extract.c`、`lutz.c`、`extract.h`、`sep.h`、`sepcore.h` | 文件头指定 LGPL-3.0-or-later。`aperture.i` 由 `aperture.c` 包含，随 SEP 库分发。[SEP 源码与许可证](src/native/vendor/sep) |
| SEP 的 `util.c` 和 `overlap.h` | `util.c` 中的 `fqcmp()` 和 `fqmedian()` 采用 LGPL，其余内容采用 MIT。`overlap.h` 源自 photutils，采用 BSD-3-Clause。[SEP 许可证](src/native/vendor/sep/licenses) |
| ERFA 2.0.1 和 SciPy 1.15.3 的 DOP853 系数表（`src/native/dop853.inc`） | 各自采用 BSD 三条款，分发时保留上游版权、条件和免责声明。[ERFA 许可证](src/native/vendor/erfa/LICENSE) · [SciPy 声明](notices/scipy-DOP853.txt) |

**分发含 SEP 的程序。** `OccultAstro.dll` 将 SEP 的目标文件与项目的天文计算代码链接在一起。SEP 及其在该库中的使用受 LGPL 约束。按本项目方式分发该 DLL 时，应随包提供匹配版本的 SEP 和本地天文计算源码、构建脚本、上游声明以及 GPLv3 和 LGPLv3 全文。接收者可编辑 `src/native/vendor/sep/` 中的源码，运行 `src\native\build-astro.cmd`，然后用生成的 DLL 启动桌面程序。[LGPLv3 第 4 条](src/native/vendor/sep/licenses/LGPL_LICENSE.txt) · [GPLv3 全文](src/native/vendor/sep/licenses/GPL-3.0.txt)

项目作者明确允许接收者为行使 LGPL 权利修改 SEP，使用所附的应用代码与修改后的 SEP 重新组合、链接、安装和运行，并为调试这些修改进行逆向工程。项目自有部分的非商用条款不限制这些权利，也不限制接收者依据上游许可单独使用或分发第三方材料。
