using System.Text;

namespace Cleanarr.Authentication;

/// <summary>
///     The <c>hash-password</c> command. It runs before any host or configuration is created. The password is read
///     from the terminal without echo, or as one line of redirected input, and never from the command line. Prompts
///     and errors go to stderr, so stdout carries only the hash.
/// </summary>
public static class AdminPasswordHashCommand
{
    private const string CommandName = "hash-password";

    /// <summary>
    ///     Whether <paramref name="args" /> asks for this command. Extra arguments still count, so that a password typed
    ///     on the command line is refused here instead of starting the application.
    /// </summary>
    public static bool IsRequested(string[] args) =>
        args is [CommandName, ..];

    /// <summary>Runs against the console and returns the process exit code.</summary>
    public static int Run(string[] args)
    {
        if (Console.IsInputRedirected)
            return Run(args, Console.In, Console.Out, Console.Error);

        if (HasExtraArguments(args, Console.Error))
            return 1;

        Console.Error.Write("Password: ");
        var password = ReadHidden();
        Console.Error.Write("Confirm password: ");
        var confirmation = ReadHidden();

        if (password == confirmation)
            return Emit(password, Console.Out, Console.Error);

        Console.Error.WriteLine("The passwords do not match.");

        return 1;
    }

    /// <summary>Refuses extra arguments, then reads the password from <paramref name="input" />.</summary>
    public static int Run(string[] args, TextReader input, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(error);

        return HasExtraArguments(args, error) ? 1 : Run(input, output, error);
    }

    /// <summary>Reads one line from <paramref name="input" />, then writes its hash to <paramref name="output" />.</summary>
    public static int Run(TextReader input, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        // Some terminals look redirected, Git Bash under mintty for one. There the command would otherwise seem to hang.
        error.WriteLine(
            "Input is redirected, so the password is read as one line and is not hidden or confirmed. " +
            "Type it now if this is a terminal.");

        return Emit(input.ReadLine() ?? "", output, error);
    }

    private static bool HasExtraArguments(string[] args, TextWriter error)
    {
        if (args.Length <= 1)
            return false;

        // The arguments are not repeated, because one of them may be the password.
        error.WriteLine($"Usage: {CommandName}. It takes no arguments and asks for the password itself.");

        return true;
    }

    private static int Emit(string password, TextWriter output, TextWriter error)
    {
        if (password.Length < AdminPasswordHash.MinimumPasswordLength)
        {
            error.WriteLine($"The password must be at least {AdminPasswordHash.MinimumPasswordLength} characters.");

            return 1;
        }

        if (password.Length > AdminPasswordHash.MaximumPasswordLength)
        {
            error.WriteLine($"The password must be at most {AdminPasswordHash.MaximumPasswordLength} characters.");

            return 1;
        }

        output.WriteLine(AdminPasswordHash.Hash(password));

        return 0;
    }

    private static string ReadHidden()
    {
        var password = new StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(true);

            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();

                return password.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0)
                    password.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }
    }
}
