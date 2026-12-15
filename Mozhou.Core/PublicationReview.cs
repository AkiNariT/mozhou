using System.Text;

namespace Mozhou.Core;

public sealed record PublicationReview(int Chapters,int Empty,int Untitled,int Duplicate,int Spacing)
{
    public string Report => $"正文章节 {Chapters}　空章 {Empty}　无标题 {Untitled}　重名 {Duplicate}\n"+
        $"有多余空白或缩进不统一的章节 {Spacing} 个。\n\n"+
        "可将导出副本的非空段落统一为首行两个全角空格，清除段末空白及连续多余空行。"+
        "含 Markdown、代码或特殊排版时，建议保留原样。原稿、历史和章节标题均保持不变。";

    public static PublicationReview Scan(NovelProject book)
    {
        var titles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count=0,empty=0,untitled=0,duplicate=0,spacing=0;
        foreach(var e in book.Entries)
        {
            if(e.Kind!="chapter")continue;
            count++;
            if(string.IsNullOrWhiteSpace(e.Title))untitled++;
            else if(!titles.Add(e.Title.Trim()))duplicate++;
            if(string.IsNullOrWhiteSpace(e.Content)){empty++;continue;}
            bool blank=false,changed=false,any=false;
            foreach(var line in e.Content.AsSpan().EnumerateLines())
            {
                if (line.Trim().IsEmpty)
                {
                    if(!any || blank || line.Length>0)changed=true;
                    blank=true;
                }
                else
                {
                    if(!line.StartsWith("　　") || line.Length!=line.Trim().Length+2)changed=true;
                    blank=false;any=true;
                }
                if(changed)break;
            }
            if(changed||blank)spacing++;
        }
        return new(count,empty,untitled,duplicate,spacing);
    }

    public static NovelProject Format(NovelProject book)
    {
        var copy=book.CreateSaveSnapshot();
        foreach(var e in copy.Entries)
        {
            if(e.Kind!="chapter")continue;
            var result=new StringBuilder();
            bool gap=false;
            foreach(var row in e.Content.AsSpan().EnumerateLines())
            {
                var line=row.Trim();
                if(line.IsEmpty){gap=true;continue;}
                if(result.Length!=0)result.Append(gap?"\n\n":"\n");
                result.Append("　　").Append(line);
                gap=false;
            }
            e.Content=result.ToString();
        }
        return copy;
    }
}

public sealed partial class ProjectStore
{
    public void ExportReviewed(string destination,string format,bool typeset,bool overwrite)
    {
        ThrowIfDisposed();
        if(format is not ("md" or "txt" or "docx" or "epub") ||
           !Path.GetExtension(destination).Equals("."+format,StringComparison.OrdinalIgnoreCase))
            throw new IOException("请检查导出格式和文件扩展名。");
        var book=_project??Load();
        var prepared=typeset?PublicationReview.Format(book):book;
        if(format is "md" or "txt")Export(destination,format=="md",prepared,overwrite);
        else WritePublication(destination,overwrite,prepared);
    }
}
