// Makes the update file that installed apps can open: pack <MACloudSync.exe> <update.key> <output.macsupdate>
using MACloudSync.Core;

if (args.Length != 3) { Console.Error.WriteLine("Usage: pack <MACloudSync.exe> <update.key> <output" + UpdateFile.Extension + ">"); return 1; }
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[2]))!);
UpdateFile.Write(args[0], args[2], File.ReadAllBytes(args[1]));
Console.WriteLine($"{args[2]}: {new FileInfo(args[2]).Length:N0} bytes");
// What installed apps read first: the version and the hash of the newest update file.
var version = Path.GetFileNameWithoutExtension(args[2]).Split('-')[^1];
File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[2]))!, "latest.txt"), $"{version} {Library.HashFile(args[2])}\n");
return 0;
