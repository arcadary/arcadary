namespace Arcadary.Core;

internal static class WritableDisk
{
    internal static byte[]? Read(string path)
    {
        try
        {
            LibraryPath.RejectLink(path);
            using var file = File.OpenRead(path);
            string extension = Path.GetExtension(path);
            bool amiga = extension == ".adf";
            if (amiga)
                AmigaDisk.Validate(file.Length);
            else if (file.Length <= 0 || file.Length > C64Media.MaxBytes)
                throw new InvalidDataException("The private Commodore 64 disk has an unexpected size.");
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            if (!amiga)
                C64Media.ValidateWritableDisk(bytes, extension);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
