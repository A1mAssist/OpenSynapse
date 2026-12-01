# Razer Web Driver (WebHID)

纯网页的雷蛇外设配置页。没有本地服务、没有 Electron、没有原生桥；所有 HID 读写都在浏览器标签页里完成。

## 运行

WebHID 需要安全上下文，不能直接双击 `index.html`。在 `razer-webhid` 目录起一个静态服务器：

```powershell
python -m http.server 8080
```

然后打开：

```text
http://localhost:8080
```

浏览器要求：Chrome / Edge / Chromium 89+。Firefox 和 Safari 不支持 WebHID。

## 当前能力

- 雷蛇 VID `0x1532`，90 字节 feature report，report ID `0`
- 自动探测 transaction id（`0x1F` / `0xFF` / `0x3F` / `0x9F` / `0x08` / `0x80`）
- 固件、序列号、电量、充电状态
- 鼠标：DPI 读写（现代 / legacy 双路径）、轮询率读写（标准 / HyperPolling 双路径）
- 键盘：固件、序列号、轮询率、亮度、经典静态灯色（设备支持时）
- 经典灯光：颜色、亮度、Static / Spectrum / Breathing / Off
- 写入后自动读回；读回不一致会在提示里标出
- 本地配置保存到 `localStorage`，不经过服务器

## 明确没有做的

- 按键重映射和宏：需要每台设备的键位表、板载配置布局和恢复路径，不能盲写
- 后台常驻、全局快捷键、游戏自动切换：纯网页做不到
- 被 Chromium 判定为受保护集合的设备/接口：浏览器会直接拒绝，页面无法绕过
- Blade 整机控制：当前只处理外设 HID
- 64 字节 `rzDevice40` 协议家族：当前只实现 90 字节经典报文，遇到这类接口会明确报 feature report 长度错误

## 常见错误

**`NotAllowedError` / `Failed to write the feature report`**

选到了被 Chromium 保护的接口。重新点「连接设备」，选择另一个雷蛇 HID 接口；如果所有接口都失败，这台设备在当前浏览器版本上无法用纯 WebHID 控制。

**`Feature report buffer too long (91 > 5)`**

选到了只有 5 字节 feature report 的接口。换一个接口，不要改报文长度。

**设置不生效**

先退出雷云。Synapse 可能覆盖网页写入，尤其是灯光和 DPI。

**设备没有响应**

部分设备需要进入驱动模式。页面里有「驱动模式」开关；测试完记得恢复普通模式。

## 设备适配

`devices.json` 负责名称、分类、transaction 候选和无线的封面 ID。能力不写死，连接后通过只读命令探测：

- DPI：读 `04:85`，失败回退 `04:81`
- 轮询：读 `00:85`，失败回退 `00:C0`
- 亮度：依次探测区域 `0x05`、`0x04`、`0x01`、`0x00`
- 电量：读 `07:80`

新增设备时先把 PID 加进 `devices.json`，再用「诊断」按钮看探测结果。只有读命令成功后才显示对应控件。

## 文件

- `index.html`：页面结构
- `styles.css`：深色硬件测试台界面（OpenSynapse 同源色板，Titillium Web）
- `OpenSynapseLogo.svg`：主程序同源 logo
- `razer.js`：WebHID 传输、CRC、命令和探测
- `app.js`：设备列表、面板、配置和日志
- `images.js`：设备封面 URL 回退和会话级缓存
- `devices.json`：已知 PID 的名称/分类/transaction 候选/无线封面 ID

## 设备缩略图

缩略图 URL 与主程序的 `StudioProductImageService` 一致：dashboard 布局，最后回退 legacy cover。网页按分类先试常用布局（鼠标布局 0，键盘/整机布局 1），再试另一个布局。无线型号通过 `devices.json` 的 `coverId` 落到有线型号的封面；全部失败时显示设备首字母。图片直接从 Razer CDN 加载，URL 只含 productId，不包含 HID 数据或本地日志；页面不代理、不保存图片字节。

## 安全边界

- 不提供任意 raw HID 发送框；只暴露语义化操作
- 每次写入都做读回校验
- 不自动进入驱动模式；需要用户明确勾选
- 日志只存在当前页面内存里，不上传
