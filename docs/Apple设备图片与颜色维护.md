# Apple 设备图片与颜色维护指南

更新日期：2026-12-19

本文用于后续新增或更新 Apple 设备图片、ProductType 和颜色映射。程序运行时不依赖 Apple 网站、爱思助手或 Apple Devices 安装包；目录与图片均随应用程序和 MSI 一起发布。

## 1. 当前覆盖范围

- 官方图片目录：109 个图片条目、179 个唯一 ProductType。
- 覆盖 Apple 官方识别页列出的 iPhone、iPad 和 iPod touch 机型；iPod touch 第 5 代包含不同发布版本的图片记录。
- 颜色目录：66 组、221 个产品型号，包含外壳颜色、面板颜色、设备颜色代码及色值。
- Apple 官方识别来源：
  - iPhone：https://support.apple.com/zh-cn/108044
  - iPad：https://support.apple.com/zh-cn/108043
  - iPod：https://support.apple.com/zh-cn/103823
- 图片原始文件来源域名为 `cdsassets.apple.com`，目录保留每个文件的原始地址、识别页和技术规格页。

## 2. 相关文件

- 图片目录：`KouAppleManager/Assets/DeviceImages.json`
- 图片文件：`KouAppleManager/Assets/Devices/`
- 图片运行时索引：`KouAppleManager/Models/DeviceImageCatalog.cs`
- 颜色目录：`KouAppleManager/Assets/DeviceColors.json`
- 颜色匹配逻辑：`KouAppleManager/Services/DeviceColorCatalog.cs`
- 图片验证测试：`KouAppleManager.Tests/DeviceImageCatalogTests.cs`
- 项目资源声明：`KouAppleManager/KouAppleManager.csproj`

`Assets/Devices/*.*` 已由通配符加入 WPF Resource。新增图片时通常不需要修改 `.csproj`，但必须把文件放进该目录并在 `DeviceImages.json` 中登记。

## 3. ProductType 是图片匹配键

程序使用设备返回的 `ProductType` 精确匹配图片，不再仅按“iPhone / iPad / iPod”大类套用图片。

常见示例：

| 设备 | ProductType |
| --- | --- |
| iPad Air（第 1 代） | `iPad4,1`、`iPad4,2`、`iPad4,3` |
| iPad mini 2 | `iPad4,4`、`iPad4,5`、`iPad4,6` |
| iPad mini 3 | `iPad4,7`、`iPad4,8`、`iPad4,9` |
| iPad mini 4 | `iPad5,1`、`iPad5,2` |
| iPad mini 6 | `iPad14,1`、`iPad14,2` |
| iPad mini（A17 Pro） | `iPad16,1`、`iPad16,2` |
| 11 英寸 iPad Pro（第 4 代，M2） | `iPad14,3`、`iPad14,4` |
| iPod touch（第 6 代） | `iPod7,1` |
| iPod touch（第 7 代） | `iPod9,1` |

注意：同一销售机型通常有 Wi‑Fi、蜂窝网络或地区版本，必须把所有对应 ProductType 都写入同一个图片条目。

可通过以下命令读取真实设备字段：

```powershell
ideviceinfo.exe -k ProductType
ideviceinfo.exe -k HardwareModel
ideviceinfo.exe -k ModelNumber
ideviceinfo.exe -k DeviceColor
ideviceinfo.exe -k DeviceEnclosureColor
ideviceinfo.exe -k DeviceHousingColor
ideviceinfo.exe -k DeviceBackingColor
ideviceinfo.exe -k DeviceCoverGlassColor
```

未登记的新 ProductType 会显示“此机型官方图片待更新”占位状态，不会回退到其他机型图片。

## 4. DeviceImages.json 条目格式

```json
{
  "Name": "iPad mini 3",
  "ProductTypes": ["iPad4,7", "iPad4,8", "iPad4,9"],
  "File": "iPad-identify-ipad-mini3.png",
  "ImageUrl": "https://cdsassets.apple.com/live/7WUAS350/images/ipad/ipad/identify-ipad-mini3.png",
  "SourcePage": "https://support.apple.com/zh-cn/108043",
  "Specifications": "https://support.apple.com/kb/SP709?locale=zh_CN",
  "SHA256": "2403F5CD54D1AFD012B8A886D13D18A306443EBD3169B84DDBDD234C97D4D3EC",
  "Bytes": 616522
}
```

字段说明：

- `Name`：Apple 官方机型名称，用于界面提示和维护。
- `ProductTypes`：该图片对应的全部内部产品型号。
- `File`：`Assets/Devices` 下的文件名，不包含目录。
- `ImageUrl`：Apple 官方图片原始地址，不在运行时请求。
- `SourcePage`：Apple 官方识别页。
- `Specifications`：Apple 官方技术规格页；没有独立页面时可为空字符串。
- `SHA256`：本地图片文件的 SHA-256，大写十六进制。
- `Bytes`：本地图片文件字节数。

同一 ProductType 出现多次时，运行时采用目录中最先出现的条目。iPod touch 第 5 代不同发布版本可能共用 `iPod5,1`；仅凭 ProductType 无法区分所有销售变体，因此默认使用目录中第一条记录。

## 5. 新增 Apple 产品图片

1. 连接真实设备并记录 `ProductType`，不要根据外观猜测。
2. 在 Apple 官方识别页找到新机型，确认 Wi‑Fi、蜂窝和地区版本的完整 ProductType 列表。
3. 下载该机型在 `cdsassets.apple.com` 上的原始 PNG/JPEG，不使用第三方渲染图代替。
4. 将文件放入 `KouAppleManager/Assets/Devices/`。推荐命名：`设备系列-Apple原始文件名.扩展名`。
5. 在 `DeviceImages.json` 中新增条目，保留来源和技术规格链接。
6. 计算并更新哈希和文件大小：

```powershell
$path = ".\KouAppleManager\Assets\Devices\iPad-new-model.png"
(Get-FileHash $path -Algorithm SHA256).Hash
(Get-Item $path).Length
```

7. 运行本文的验证命令。若图片被替换但文件名不变，也必须重新计算 `SHA256` 和 `Bytes`。

## 6. DeviceColors.json 格式

颜色目录按机型组保存，每个组包含 `ProductTypes` 和 `Colors`：

```json
{
  "ProductTypes": ["iPad14,3", "iPad14,4"],
  "Colors": [
    {
      "Name": "深空灰色",
      "Hex": "#636366",
      "Codes": ["1"],
      "FrontName": "黑色",
      "FrontHex": "#3B3B3C",
      "FrontCodes": ["1"]
    }
  ]
}
```

- `Codes`：与外壳相关的设备字段值，可为数字代码，也可能为 `#RRGGBB`。
- `Name` / `Hex`：外壳颜色名称和用于界面色板的色值。
- `FrontCodes`：面板或盖板玻璃字段值。
- `FrontName` / `FrontHex`：面板颜色名称和色值。

颜色匹配优先级：`DeviceHousingColor`、`DeviceEnclosureColor`、`DeviceColor`、`DeviceBackingColor`。面板使用 `DeviceCoverGlassColor`。`0`、`-1` 和未知值不会被强行映射为黑色或白色。

序列号不是颜色解码算法。它仅作为本地设备档案缓存键，在本次设备字段无法匹配时回退到该设备上一次成功匹配的颜色。缓存位置为 `%LOCALAPPDATA%\KouAppleManager\DeviceColors.json`。

## 7. 新增或更新颜色

1. 优先读取真实设备的 Housing / Enclosure / CoverGlass 字段。
2. 在 Apple 官方技术规格或选购页核对颜色名称。
3. 将新 ProductType 加入已有颜色组；如果该机型使用不同代码或颜色组，则新建独立组，不要复用其他机型的代码。
4. 为每种外壳颜色填写 `Codes`，为面板填写 `FrontCodes`；未知值保持未知，不要猜测。
5. 在 `Test1.cs` 的颜色测试中添加典型机型和未知代码用例。
6. 运行全部单元测试和实机测试。

## 8. 验证与发布

在解决方案根目录执行：

```powershell
# 编译
 dotnet build .\KouAppleManager.slnx -c Release

# 单元测试（不操作真实设备）
 dotnet test .\KouAppleManager.Tests\KouAppleManager.Tests.csproj -c Release --filter "TestCategory!=Integration"

# 实机测试（会读写测试文件，执行前确认设备已连接并授权）
 dotnet test .\KouAppleManager.Tests\KouAppleManager.Tests.csproj -c Release --filter "TestCategory=Integration"

# 发布、签名、生成 MSI 并执行 ICE 校验
 .\KouAppleManager\Installer\Build.ps1
```

`DeviceImageCatalogTests` 会逐一打开所有嵌入图片并重新计算 SHA-256。任何漏图、错误打包或文件被替换但未更新哈希，测试都会失败。

## 9. 更新检查清单

- [ ] ProductType 来自真实设备或可靠官方资料。
- [ ] iPad mini、Air、Pro 及不同尺寸没有混用图片。
- [ ] Wi‑Fi、蜂窝和地区版本均已登记。
- [ ] 图片文件存在且能在 WPF Resource 中打开。
- [ ] `SHA256`、`Bytes` 与本地文件一致。
- [ ] Apple 来源页、图片地址和技术规格链接已保留。
- [ ] 新颜色字段已用真实设备验证。
- [ ] 未知机型仍显示占位状态，而非其他机型图片。
- [ ] 单元测试、实机回归和 MSI 安装验证通过。

Apple、iPhone、iPad 和 iPod touch 是 Apple Inc. 的商标；设备图片版权归 Apple Inc. 所有。目录保留官方来源以便核查与后续维护。
