using Outpost;
try{
    if(args.Length<3||args.Length%2==0)throw new ArgumentException("Use code, prepare, verify, copy or publish with --out <folder>. See HANDOVER.md.");
    var options=new Dictionary<string,List<string>>();
    for(int i=1;i<args.Length;i+=2){
        if(!options.TryGetValue(args[i],out var list))options.Add(args[i],list=[]);
        list.Add(args[i+1]);
    }
    string Get(string name)=>options.TryGetValue("--"+name,out var values)&&values.Count==1?values.Single():throw new ArgumentException("Supply --"+name+" once.");
    var output=Get("out");
    bool local=options.TryGetValue("--test",out var test)&&test.Single()=="localhost";
    // The code is only ever read from a file: never typed here, never printed.
    Locker? Key()=>local&&!options.ContainsKey("--code-file")?null:new Locker(File.ReadLines(Get("code-file")).First(l=>l.Trim()!=""));
    switch(args[0]){
        case "code":
            using(var file=new StreamWriter(Safe.Create(Path.GetFullPath(output)))){
                file.WriteLine(Locker.NewCode());file.WriteLine();
                file.WriteLine("This is the access code of Last Light Outpost. Only give it to friends.");
                file.WriteLine("Keep this file: every new version is locked with the same code.");
            }
            Console.WriteLine("A new code lies in the file."); break;
        case "prepare":
            var m=Pack.Prepare(Get("game"),Get("version"),Get("notes"),options["--source"].ToArray(),Get("launcher"),output,Key(),local,options.TryGetValue("--unsigned",out var bare)?bare.Single():null);
            Console.WriteLine($"Prepared {m.Game} with {m.Files.Length} files."); break;
        case "verify": Console.WriteLine("Rebuilt and verified "+Pack.Verify(output,Key(),local).Game);break;
        case "copy":Console.WriteLine($"Copied {Pack.Copy(output,Get("to"),Key(),local)} new parts. All parts verified.");break;
        case "publish":Console.WriteLine($"{Pack.Publish(output,Get("repo"),Key()??throw new ArgumentException("Supply --code-file."))} new parts are up and compared. The version is a draft: review it on GitHub.");break;
        default:throw new ArgumentException("Unknown command.");
    }
    return 0;
}catch(Exception e){Console.Error.WriteLine("Release stopped. "+e.Message);return 1;}