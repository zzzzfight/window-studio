; WindowStudio 插件加载自检脚本
;
; 用法一（交互式 AutoCAD）：APPLOAD 加载本文件，然后输入 WSTEST
; 用法二（无界面 Core Console）：
;   accoreconsole.exe /i 图纸.dxf /s load-test.lsp
; （本仓库的沙箱环境里 accoreconsole 会以 0xC06D007E 退出，未能在此验证，
;   需在你自己机器的 AutoCAD 里跑一次。）

(defun c:WSTEST ( / dll)
  (setq dll (strcat (getvar "MYDOCUMENTSPREFIX")
                    "\\..\\Roaming\\Autodesk\\ApplicationPlugins\\"
                    "WindowStudio.bundle\\Contents\\Windows\\WindowStudio.dll"))
  (if (findfile dll)
    (progn
      (princ (strcat "\n找到插件: " dll))
      (command "_.NETLOAD" dll)
      (princ "\nNETLOAD 已执行。可用命令: WS_EXTRUDE")
    )
    (princ (strcat "\n未找到插件 DLL: " dll
                   "\n请先把 WindowStudio.bundle 复制到 %APPDATA%\\Autodesk\\ApplicationPlugins\\"))
  )
  (princ)
)

(princ "\nWindowStudio 自检脚本已加载，输入 WSTEST 运行。")
(princ)
