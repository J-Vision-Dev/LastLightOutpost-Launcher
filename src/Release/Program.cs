using Outpost;
try{
    if(args.Length<3||args.Length%2==0)throw new ArgumentException("Use prepare, verify, copy or publish with --out <folder>. See HANDOVER.md.");
    var options=new Dictionary<string,List<string>>();
    for(int i=1;i<args.Length;i+=2){
        if(!options.TryGetValue(args[i],out var list))options.Add(args[i],list=[]);
        list.Add(args[i+1]);
    }
    string Get(string name)=>options.TryGetValue("--"+name,out var values)&&values.Count==1?values.Single():throw new ArgumentException("Supply --"+name+" once.");
    var output=Get("out");
    bool local=options.TryGetValue("--test",out var test)&&test.Single()=="localhost";
    switch(args[0]){
        case "prepare":
            var m=Pack.Prepare(Get("game"),Get("version"),Get("notes"),options["--source"].ToArray(),Get("launcher"),output,local);
            Console.WriteLine($"Prepared {m.Game} with {m.Files.Length} files."); break;
        case "verify": Console.WriteLine("Rebuilt and verified "+Pack.Verify(output,local).Game);break;
        case "copy":Console.WriteLine($"Copied {Pack.Copy(output,Get("to"),local)} new parts. All parts verified.");break;
        case "publish":Pack.Publish(output,Get("repo"));Console.WriteLine("Draft created. Review it on GitHub.");break;
        default:throw new ArgumentException("Unknown command.");
    }
    return 0;
}catch(Exception e){Console.Error.WriteLine("Release stopped. "+e.Message);return 1;}
