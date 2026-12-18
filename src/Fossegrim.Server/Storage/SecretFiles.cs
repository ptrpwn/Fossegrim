namespace Fossegrim.Server.Storage;

/// <summary>Secrets, one file each, in the directory that only the user of the server can read.</summary>
internal sealed class SecretFiles(DataDirectory directory)
{
	/// <summary>Returns <c>null</c> when there is no such secret.</summary>
	public byte[]? Read(string name)
	{
		var path = PathOf(name);
		return File.Exists(path) ? File.ReadAllBytes(path) : null;
	}

	/// <summary>Writes all or nothing, so that a crash does not leave half a secret.</summary>
	public void Write(string name, byte[] content)
	{
		var temporary = PathOf($"{name}.new");
		File.Delete(temporary);
		var options = new FileStreamOptions
		{
			Mode = FileMode.CreateNew,
			Access = FileAccess.Write,
			UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
		};
		using (var file = new FileStream(temporary, options))
		{
			file.Write(content);
			file.Flush(flushToDisk: true);
		}
		File.Move(temporary, PathOf(name), overwrite: true);
	}

	public void Remove(string name) => File.Delete(PathOf(name));

	public string PathOf(string name) => Path.Combine(directory.SecretsDirectory, name);
}
