using Mozhou.Core;

internal static class WritingAidChecks
{
    public static void Run(string root)
    {
        var book=ProjectContent.CreateDemo();
        var first=book.Entries[0];
        first.Content="  初见  \r\n\r\n \t\n　再见\t\n";
        book.Entries.Add(new NovelEntry{Kind="character",Title="知夏",Summary="短名"});
        book.Entries.Add(new NovelEntry{Kind="chapter-bin",Title="已删",Content="不要导出"});
        book.Entries.Add(new NovelEntry{Kind="chapter",Title=first.Title});
        void Require(bool condition,string name){if(!condition)throw new Exception(name);}
        Require(WritingAids.Person(book,"遇见林知夏。",4)?.StartsWith("林知夏") == true,"hover prefers the full name");
        Require(WritingAids.Person(book,"林知夏和我",3)==null,"hover ends at the final name character");
        Require(DeskReference.List(book,"已删").Count==0,"deleted chapter excluded from side pane");
        Require(!ProjectContent.BuildPrompt(book,book.Entries[^2],"核对",true,null,true).Contains("不要导出"),"deleted text cannot enter an AI prompt");
        var totals=new WritingTotals();
        totals.Days[new DateOnly(2024,2,28)]=-20;
        var weeks=WritingAids.Calendar(totals,new(2024,2,1),new(2024,2,28));
        Require(weeks.Count==29 && weeks[0].Column==3 && weeks[27].Net==-20 && weeks[28].Future,"leap day and negative counts");
        var bindings=new WritingBindings();
        bindings.Set(0,"J");bindings.Set(1,"K");bindings.Save(root);
        Require(WritingBindings.Load(root).Get(1)=="K","shortcut mapping survives reopen");
        try {bindings.Set(0,"K");throw new Exception("duplicate shortcut accepted");}catch(ArgumentException){}
        Require(bindings.Get(0)=="J","failed shortcut changes are atomic");
        var scan=PublicationReview.Scan(book);
        Require(scan.Empty==1 && scan.Duplicate==1 && scan.Spacing>0 && scan.Chapters==2,"publication checks skip non-chapters");
        var result=PublicationReview.Format(book);
        Require(result.Entries[0].Content=="　　初见\n\n　　再见" && first.Content.Contains("\r\n"),"paragraph format edits a copy only");
        Require(PublicationReview.Format(result).Entries[0].Content==result.Entries[0].Content,"formatting is idempotent");
        using var store=new ProjectStore(Path.Combine(root,"desk.mozhou"));
        store.Save(book);
        foreach(var ext in new[]{"txt","md","docx","epub"})
        {
            var path=Path.Combine(root,"draft."+ext);
            store.ExportReviewed(path,ext,true,true);
            string content=ext is "txt" or "md"?File.ReadAllText(path):string.Join("\n",BookExchange.Import(path).Entries.Select(e=>e.Content));
            Require(content.Contains("初见") && !content.Contains("不要导出"),"export selection "+ext);
            if(ext is "txt" or "md")Require(content.Contains("　　初见"),"indent "+ext);
        }
        Require(store.ListHistory().Count==0 && store.Load().Entries[0].Content==first.Content,"exports do not write back to the source");
    }
}
