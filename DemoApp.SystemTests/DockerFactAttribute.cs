namespace DemoApp.SystemTests;

// DOCKER-ONLY: needs the compose stack in DemoApp.SystemTests/docker-compose.yml (SQL Server + Service Bus emulator)
// and SYSTEMTESTS_SQL_PASSWORD set to the same password the stack was started with.
// Skipped unless SYSTEMTESTS_DOCKER=1, so a plain `dotnet test` on a machine without Docker stays green.
public sealed class DockerFactAttribute : FactAttribute
{
    public const string EnableVariable = "SYSTEMTESTS_DOCKER";
    public const string PasswordVariable = "SYSTEMTESTS_SQL_PASSWORD";

    public DockerFactAttribute()
    {
        if (Environment.GetEnvironmentVariable(EnableVariable) != "1")
        {
            Skip = $"Docker-only system test. Start the compose stack and set {EnableVariable}=1 to run it.";
        }
        else if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PasswordVariable)))
        {
            Skip = $"{PasswordVariable} is not set.";
        }
    }
}
