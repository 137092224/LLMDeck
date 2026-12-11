using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Qwen4Deploy
{
    /// <summary>
    /// 程序入口。
    ///
    /// v2.2 起: WinExe 没有控制台, MainForm 构造函数里任何异常都会直接杀掉进程、窗口都不出现,
    /// 所以这里加了三层诊断, 保证不会再静默失败:
    ///   1. 启动跟踪 startup.log (每步带时间戳)
    ///   2. 全局异常处理 (UI 线程 + 非 UI 线程), 写 startup-error.log 并弹框
    ///   3. Main 里整个启动过程包 try/catch, 异常先记日志再弹框
    ///
    /// v3 改动:
    ///   - 加单实例互斥: 双开两个窗口会互相抢端口、互相杀对方的 llama-server 进程。
    ///   - 区分"启动期异常"和"运行期异常": 运行期异常不再弹"启动失败"误导用户去删配置。
    ///
    /// 日志位置: %APPDATA%\LLMDeck\startup.log / startup-error.log
    /// </summary>
    static class Program
    {
        private static Mutex singleInstance;

        private static string DiagDir
        {
            get
            {
                try { return AppConfig.ConfigDir; }
                catch { return Path.GetTempPath(); }
            }
        }

        // 绝不抛异常的启动跟踪 (写日志失败也吞掉, 不能反过来把启动搞崩)
        private static void TraceStart(string step)
        {
            try
            {
                Directory.CreateDirectory(DiagDir);
                File.AppendAllText(Path.Combine(DiagDir, "startup.log"),
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + step + "\r\n", Encoding.UTF8);
            }
            catch { }
        }

        // 致命异常: 写完整错误日志 + 弹框告诉用户, 绝不静默退出
        private static void ReportFatal(Exception ex, string where, bool startup)
        {
            string errLog = null;
            try
            {
                Directory.CreateDirectory(DiagDir);
                errLog = Path.Combine(DiagDir, "startup-error.log");
                File.AppendAllText(errLog,
                    "==== " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + where + " ====\r\n"
                    + ex.GetType().FullName + ": " + ex.Message + "\r\n"
                    + (ex.StackTrace ?? "(无堆栈)") + "\r\n\r\n", Encoding.UTF8);
            }
            catch { }
            try
            {
                if (startup)
                {
                    MessageBox.Show("启动失败 (" + where + "):\n\n" + ex.GetType().Name + ": " + ex.Message
                        + "\n\n完整错误已写入:\n" + (errLog ?? Path.Combine(DiagDir, "startup-error.log"))
                        + "\n\n请把这个文件的内容发给开发者, 或先删除 %APPDATA%\\LLMDeck\\config.json 后重试。",
                        "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                else
                {
                    MessageBox.Show("程序运行出错 (" + where + "):\n\n" + ex.GetType().Name + ": " + ex.Message
                        + "\n\n程序会继续运行, 不需要重启。完整错误已写入:\n"
                        + (errLog ?? Path.Combine(DiagDir, "startup-error.log"))
                        + "\n\n如果反复出现, 请把这个文件的内容发给开发者。",
                        "程序运行出错", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch { }
        }

        [STAThread]
        static void Main()
        {
            // 产品改名后第一次运行: 把旧目录 (Qwen4Deploy) 的配置和日志搬过来
            AppConfig.MigrateLegacyDir();

            TraceStart("Main 进入");

            // 单实例: 不带 Global\ 前缀, 即"当前登录会话内唯一", 不需要任何特殊权限
            bool createdNew = true;
            try
            {
                singleInstance = new Mutex(true, "LLMDeck_SingleInstance", out createdNew);
            }
            catch (Exception ex)
            {
                TraceStart("单实例检查失败, 忽略: " + ex.Message);
                createdNew = true;
            }
            if (!createdNew)
            {
                TraceStart("已有实例在运行, 本次直接退出");
                try
                {
                    MessageBox.Show("LLMDeck 已经在运行了。\n\n请到任务栏或右下角托盘里找已有的窗口。",
                        "已在运行", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch { }
                return;
            }

            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                if (ex != null) ReportFatal(ex, "未处理异常", false);
            };
            Application.ThreadException += (s, e) => ReportFatal(e.Exception, "界面线程异常", false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            try
            {
                TraceStart("正在创建主窗口");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var form = new MainForm();
                TraceStart("主窗口已创建, 进入消息循环");
                Application.Run(form);
                TraceStart("消息循环已退出 (正常关闭)");
            }
            catch (Exception ex)
            {
                TraceStart("启动失败: " + ex.GetType().Name + ": " + ex.Message);
                ReportFatal(ex, "启动时", true);
            }
        }
    }
}
