;; WindowStudio 加载探针
;; 作用：加载插件 WindowStudio.dll，并把结果写进 cad-plugin\tmp\acad-probe.txt
;; 用法：在 AutoCAD 命令行输入 APPLOAD，选中本文件；或把本文件内容整段粘到命令行。
;; 如果 NETLOAD 弹出文件对话框，就在对话框里选中 build\WindowStudio.dll 即可。

(vl-load-com)
(setvar "SECURELOAD" 0)

(defun ws-probe ( / WSR f dll)
  (setq dll "C:/Users/张洪峰/Documents/deepseek-harness/default-workspace/window-studio/cad-plugin/build/WindowStudio.dll")
  (setq WSR (vl-catch-all-apply '(lambda () (command "_.NETLOAD" dll))))
  (setq f (open "C:/Users/张洪峰/Documents/deepseek-harness/default-workspace/window-studio/cad-plugin/tmp/acad-probe.txt" "w"))
  (write-line (strcat "ACADVER=" (getvar "ACADVER")) f)
  (write-line (strcat "SECURELOAD=" (itoa (getvar "SECURELOAD"))) f)
  (write-line (strcat "NETLOAD_ERR=" (if (vl-catch-all-error-p WSR) (vl-catch-all-error-message WSR) "none")) f)
  (write-line (strcat "CMD=" (if (getcname "WS_EXTRUDE") "FOUND" "MISSING")) f)
  (write-line (strcat "DOC=" (getvar "DWGNAME")) f)
  (close f)
  (princ "\nWS-PROBE 已写入 acad-probe.txt")
  (princ)
)

(ws-probe)
