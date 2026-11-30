<p align="center">
  <img src="src/App/Assets/Square150x150Logo.scale-200.png" width="128" height="128" alt="OpenTypeless">
</p>

<h1 align="center"><b>OpenTypeless</b></h1>

<p align="center"><b>面向 Windows 的本地语音听写、AI 角色后处理与离线字幕工具</b></p>

<p align="center">
  <b>中文</b>
  ·
  <a href="README.en.md">English</a>
</p>

<p align="center">
  <a href="https://github.com/ElluIFX/OpenTypeless/releases">下载</a>
  ·
  <a href="CHANGELOG.md">更新日志</a>
  ·
  <a href="https://github.com/ElluIFX/OpenTypeless/issues">反馈问题</a>
  ·
  <a href="LICENSE">GPL-3.0</a>
</p>

---

<p align="center">
在 Windows 任意输入框中按下快捷键即可说话转字，识别过程完全在本机离线完成，无需将录音上传到云端
</p>

<p align="center">
需要润色、翻译或按选区改写时，可通过专用快捷键或句首触发词调用自定义 AI 角色，结果自动回到原光标位置
</p>

<p align="center">
内置批量音视频字幕工作区，支持流式预览、可选 LLM 润色与 SRT / TXT 导出
</p>

<p align="center">
  <img src="docs/screenshot-dictation.png" alt="OpenTypeless 听写主界面" style="max-width: 92%; border-radius: 8px;">
</p>

## 软件特色

- **纯本地离线语音识别**：支持 Qwen3-ASR、Fun-ASR-Nano、SenseVoice-Small 与 Paraformer 四套离线识别引擎，支持 DirectML / Vulkan GPU 加速与 CPU 自动回退，内置模型包管理。
- **灵活的全局输入绑定**：支持单键、组合键与鼠标侧键，区分左右修饰键，提供长按说话、点击切换与两者均可三种模式。
- **无焦点状态浮层与安全投递**：底部抗锯齿状态浮层与实时音量指示不抢占原应用焦点；支持自动、模拟按键与剪贴板粘贴，保护原有剪贴板。
- **可定制的后处理角色与提示词生成**：支持内置自动润色与自定义角色，按需读取选区、剪贴板与热词上下文；内置 AI 提示词生成与优化。
- **多协议 LLM 服务**：原生支持 OpenAI、Anthropic 与 Google Gemini，提供流式输出、延迟与吞吐统计、Token 累计及 DPAPI 凭据加密。
- **热词本与替换规则**：集中管理专有首选词、别名与有序替换规则，同步作用于实时听写、字幕转写与角色处理。
- **离线音视频字幕生成**：拖入音视频即可本地转写并流式预览时间轴，支持追加 LLM 润色与批量导出 SRT / TXT。
- **原生 WinUI 3 与自动更新**：支持浅色/深色主题、云母/亚克力材质、中英文界面、听写历史统计与保留 `Resources` 的自动更新。

## 界面一览

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/screenshot-speech.png" alt="本地语音识别设置" style="border-radius: 6px;"><br>
      <sub><b>本地语音识别</b> · 多引擎、GPU 加速与模型管理</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/screenshot-roles.png" alt="后处理角色" style="border-radius: 6px;"><br>
      <sub><b>后处理角色</b> · 自动润色、自定义角色与提示词生成</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/screenshot-subtitles.png" alt="字幕文件生成" style="max-width: 78%; border-radius: 6px;"><br>
      <sub><b>字幕文件生成</b> · 离线批量音视频转写、LLM 润色与 SRT / TXT 导出</sub>
    </td>
  </tr>
</table>

## 致谢

本地离线语音识别引擎、模型封装与强制对齐方案基于开源项目 [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline)，特此致谢。

## 下载与许可

从 [Releases](https://github.com/ElluIFX/OpenTypeless/releases) 下载适用于 Windows 10 2004 / Windows 11 (x64) 的单文件版本。

遵循 [GNU General Public License v3.0](LICENSE) 开源。需求与问题反馈请提交至 [Issues](https://github.com/ElluIFX/OpenTypeless/issues)。
