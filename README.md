# 镜花水月 多账号登录启动器（Jing-Hua-Login）

基于 Minecraft Console Client（MCC）定制的 Windows 64 位多账号挂机启动器（支持 1.12.2 镜花水月 · 考古二区）。

## 直接下载（完整绿色便携包）

- **Windows 64 位完整包（v1.0.0，71.56 MB）**：
  [点击直接下载 MCC-Multi-SOCKS5-Windows-x64.zip](https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases/download/v1.0.0/MCC-Multi-SOCKS5-Windows-x64.zip)
- **原始直链**：
  https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases/download/v1.0.0/MCC-Multi-SOCKS5-Windows-x64.zip
- **所有历史版本与更新日志**：
  https://github.com/ITZhuang-shiy/Jing-Hua-Login/releases

> 首次使用请下载上方完整包，**完整解压到同一文件夹**后双击运行 MCC-Multi-ProxyDiagnostics.exe（无需安装额外 .NET 运行库）。后续有新版本时，软件启动会自动弹窗提示并一键在线更新重启。

## 主要功能

- **前 3 号本机直连 + IP 池自动分配**：前 3 个账号固定走本机直连 IP，第 4 个起自动分配「SOCKS5 列表」中的代理节点，每个 IP 限制最多 3 个账号；运行期间可随时新增代理扩容并测试连接。
- **意外断开 5 分钟自动重连**：账号意外掉线后自动保留原 IP 名额并进入 5 分钟倒计时重连；单会话窗口支持随时取消或点击「立即重连」。
- **自动切服与寻路 / 手动移动**：自动切入「镜花水月考古二区」并前往挂机点 (48, 70, 102)，打开会话窗口后可用键盘 WASD / 空格控制角色移动。
- **GitHub Releases 自动更新**：启动自动检查新版本并支持一键增量下载、覆盖安装与重启。

## 隐私与安全说明

- 账号密码和 SOCKS5 代理列表仅保存在用户本机 %LOCALAPPDATA%\MccMulti\ 并采用 Windows DPAPI 本机加密，不会上传到任何服务器。