#:property TargetFramework=net10.0-windows
#:property UseWindowsForms=true
#:property PublishAot=false
#:property AssemblyName=HytaleManager.Tests
#:project ../src/HytaleManager/HytaleManager.csproj
// Makes src/HytaleManager/app.ico: the sign the window draws at the top left, in every size Windows wants.
// From the main folder:  dotnet run tools/make-icon.cs
// (It has the name of the tests, so that it can use what is internal to the app. For the very first icon, take ApplicationIcon out of the project.)
using System.Drawing;
using System.Drawing.Imaging;
using HytaleManager;

int[] sizes = [16, 20, 24, 32, 48, 64, 128, 256];
var pictures = sizes.Select(size =>
{
    using var picture = new Bitmap(size, size);
    using (var g = Graphics.FromImage(picture)) AppIcon.Paint(g, new Rectangle(0, 0, size, size));
    using var png = new MemoryStream();
    picture.Save(png, ImageFormat.Png);
    return png.ToArray();
}).ToList();

using var ico = new BinaryWriter(File.Create(Path.Combine("src", "HytaleManager", "app.ico")));
ico.Write((ushort)0); ico.Write((ushort)1); ico.Write((ushort)sizes.Length);
var offset = 6 + 16 * sizes.Length;
for (var i = 0; i < sizes.Length; i++)
{
    ico.Write((byte)sizes[i]); ico.Write((byte)sizes[i]); // 256 becomes 0, as it should
    ico.Write((ushort)0); ico.Write((ushort)1); ico.Write((ushort)32);
    ico.Write(pictures[i].Length); ico.Write(offset);
    offset += pictures[i].Length;
}
foreach (var picture in pictures) ico.Write(picture);
