namespace Atom;

public static class Utils
{
    extension(string value)
    {
        public string Quoted => $"\"{value.Replace("\"", "\\\"")}\"";
    }
}
