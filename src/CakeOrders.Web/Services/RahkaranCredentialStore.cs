using System.Text.Json;
using CakeOrders.Infrastructure.Rahkaran;
using Microsoft.AspNetCore.DataProtection;

namespace CakeOrders.Web.Services;

public sealed class RahkaranCredentialStore(IWebHostEnvironment environment, IDataProtectionProvider protection)
    : IRahkaranCredentialSource
{
    private readonly string _path = Path.Combine(environment.ContentRootPath, "App_Data", "rahkaran-credentials.dat");
    private readonly IDataProtector _protector = protection.CreateProtector("CakeOrders.Rahkaran.Credentials.v1");

    public (string Username, string Password)? Read()
    {
        try
        {
            var stored = JsonSerializer.Deserialize<Credentials>(_protector.Unprotect(File.ReadAllText(_path)));
            return stored is null ? throw new InvalidDataException("Rahkaran credentials could not be read.")
                : (stored.Username, stored.Password);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public string? ReadUsername() => Read()?.Username;

    public void Save(string username, string password)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporaryPath, _protector.Protect(JsonSerializer.Serialize(new Credentials(username, password))));
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private sealed record Credentials(string Username, string Password);
}
