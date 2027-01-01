// Makes the update file that installed apps can open: pack <MACloudSync.exe> <update.key> <output.macsupdate>
using MACloudSync.Core;

if (args.Length != 3) { Console.Error.WriteLine("Usage: pack <MACloudSync.exe> <update.key> <output" + UpdateFile.Extension + ">"); return 1; }
UpdateFile.Write(args[0], args[2], File.ReadAllBytes(args[1]));
Console.WriteLine($"{args[2]}: {new FileInfo(args[2]).Length:N0} bytes");
return 0;
