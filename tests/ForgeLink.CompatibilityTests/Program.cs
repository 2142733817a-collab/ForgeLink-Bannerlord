using ForgeLink.Editor;

var root=Path.Combine(Environment.CurrentDirectory,"work","version-tests",Guid.NewGuid().ToString("N"),"steamapps");
var game=Path.Combine(root,"common","Bannerlord");
var native=Path.Combine(game,"Modules","Native"); Directory.CreateDirectory(native);
var manifest=Path.Combine(native,"SubModule.xml");
var kit=Path.Combine(root,"appmanifest_1393600.acf");
File.WriteAllText(manifest,"<Module><Version value=\"v1.5.7\"/></Module>");
File.WriteAllText(kit,"\"AppState\" { \"buildid\" \"26566104\" }");
Compatibility.CheckAt(game);
File.WriteAllText(manifest,"<Module><Version value=\"v1.5.6\"/></Module>");
MustReject(() => Compatibility.CheckAt(game),"old game");
File.WriteAllText(manifest,"<Module><Version value=\"v1.5.7\"/></Module>");
File.WriteAllText(kit,"\"buildid\" \"123\"");
MustReject(() => Compatibility.CheckAt(game),"wrong kit");
if (args.Length==1) Compatibility.CheckAt(args[0]);
Console.WriteLine("PASS: verified game and Steam Modding Kit versions accepted; mismatches rejected");
static void MustReject(Action action,string label)
{
    try { action(); } catch(InvalidOperationException) { return; }
    throw new Exception("Did not reject " + label);
}
