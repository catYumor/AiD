# AiD Pixel Favicon

本地像素 favicon 编辑器。纯 HTML/CSS/JS，不需要安装依赖，不上传图片。

## 启动

双击：

```text
tools\favicon-editor\start-favicon-editor.cmd
```

或直接打开：

```text
tools\favicon-editor\index.html
```

## 功能

- 自定义画布宽高（1–256 像素）；
- 显示格子大小独立于导出像素尺寸，可自由缩放；
- 画笔、橡皮、填充、取色；
- 色盘 + HEX 输入 + 最近使用 + 自定义常用色；
- 透明像素（棋盘格）；
- 撤销 / 重做 / 清空；
- 16 / 32 / 48 实时预览；
- 导出 PNG（按当前像素尺寸）；
- 导出 ICO（16 / 32 / 48 三尺寸，内嵌 PNG）；
- 导入 PNG/WebP 并按当前像素尺寸最近邻重采样；
- 页面标签图标实时更新，方便看真实 favicon 效果。

## 快捷键

| 键 | 动作 |
|---|---|
| `B` | 画笔 |
| `E` | 橡皮 |
| `G` | 填充 |
| `I` | 取色 |
| `Ctrl+Z` | 撤销 |
| `Ctrl+Shift+Z` / `Ctrl+Y` | 重做 |
| 右键 | 擦除 |

## 输出

- `favicon-WxH.png`
- `favicon.ico`

常用 favicon 规格：16、32、48；浏览器和 Windows 快捷方式都能读 ICO。
