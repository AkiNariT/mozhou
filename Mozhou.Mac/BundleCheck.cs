using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Mozhou.Core;

namespace Mozhou.Mac;

internal sealed partial class MainWindow
{
    // Exercise the packaged apphost, native UI backend and system SQLite in one process.
    // No real shelf, credentials or manuscripts are read by this command.
    internal static void CheckBundle(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var folder=Directory.CreateTempSubdirectory("mozhou-check-");
        int exit=1;
        var window=new MainWindow(folder.FullName)
        {
            ShowInTaskbar=false, ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Position=new PixelPoint(-12000,-12000)
        };
        desktop.MainWindow=window;
        window.Closed+=(_,_) =>
        {
            try { folder.Delete(true); }
            catch(IOException ex) { Console.Error.WriteLine(ex.Message); }
            catch(UnauthorizedAccessException ex) { Console.Error.WriteLine(ex.Message); }
            Dispatcher.UIThread.Post(()=>desktop.Shutdown(exit));
        };
        window.Opened+=async (_,_) =>
        {
            try
            {
                string path=Path.Combine(folder.FullName,"往返测试.mozhou");
                var book=ProjectContent.CreateDemo();
                using(var source=new ProjectStore(path)) source.Save(book);
                await window.OpenPath(path);
                string original=book.Entries[0].Content;
                if(window._editor.Text!=original) throw new InvalidDataException("读取正文失败。");
                window._editor.Text=original+"\n测试 🍃";
                if(!await window.FlushAsync()) throw new IOException(window._status.Text);
                await window.BackToShelf();
                using var verify=new ProjectStore(path);
                if(verify.Load().Entries[0].Content!=original+"\n测试 🍃" ||
                    verify.RestoreHistory(verify.ListHistory().Single()).Entries[0].Content!=original)
                    throw new InvalidDataException("复读或历史恢复失败。");
                Console.WriteLine("PASS Mozhou native window, system SQLite, save, reopen and restore");
                exit=0;
            }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally
            {
                window._allowClose=true;
                window.Close();
            }
        };
    }
}
