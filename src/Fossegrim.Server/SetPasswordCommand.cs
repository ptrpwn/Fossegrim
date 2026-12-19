using Fossegrim.Core.Logins;
using Fossegrim.Server.Storage;

namespace Fossegrim.Server;

/// <summary>set-password: for whoever may open the data of the server, also when the old password is forgotten.</summary>
internal sealed class SetPasswordCommand(LoginService logins, Database database, ConsoleOutput output, ConsoleInput input)
{
	public void Run()
	{
		database.RequireCurrentVersion();
		if (input.IsKeyboard)
			output.WriteLine("New password for the web interface (it is not shown; press Enter alone for a random one):");
		var password = input.ReadSecret();
		if (password.Length == 0)
		{
			output.WriteLine($"Name:     {logins.Name}");
			output.WriteLine($"Password: {logins.SetRandomPassword()}");
			return;
		}
		if (input.IsKeyboard)
		{
			output.WriteLine("Once more:");
			if (input.ReadSecret() != password)
				throw new CommandException("The two are not the same. The password stays as it was.");
		}
		if (!logins.SetPassword(password))
			throw new CommandException(
				$"The password must have {LoginService.MinPasswordLength} to {LoginService.MaxPasswordLength} characters.");
		output.WriteLine($"The password of {logins.Name} is set. Everyone has to sign in again.");
	}
}
