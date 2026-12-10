# TaskTracker API

ASP.NET Core backend for TaskTracker. It authenticates users with JWT, enforces team roles and task permissions, and stores workspace data in SQL Server through Entity Framework Core. SignalR delivers chat messages, presence updates, and workspace notifications to the [Angular frontend](https://github.com/ErenErarslan322/TaskTrackerUI).

## Run in Visual Studio

### 1. Install the development tools

- [Visual Studio 2026](https://learn.microsoft.com/en-us/dotnet/core/install/windows#net-versions-and-visual-studio) with the **ASP.NET and web development** workload and the .NET 10 SDK.
- SQL Server or SQL Server LocalDB. The example below uses LocalDB on Windows.

Clone this repository or download and extract its ZIP. Open `TaskTrackerAPI.slnx` in Visual Studio.

### 2. Configure the database and JWT

In a PowerShell terminal at the repository root, save your connection string and a development signing key in .NET User Secrets. Replace the sample connection string if you use a different SQL Server instance.

```powershell
$apiProject = '.\TaskTrackerAPI\TaskTrackerAPI.csproj'
$connection = 'Server=(localdb)\MSSQLLocalDB;Database=TaskTracker;Trusted_Connection=True;TrustServerCertificate=True'
dotnet user-secrets set --project $apiProject 'ConnectionStrings:DefaultConnection' $connection

$keyBytes = New-Object byte[] 32
$keyGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $keyGenerator.GetBytes($keyBytes)
    @{ 'Jwt:SigningKey' = [Convert]::ToBase64String($keyBytes) } |
        ConvertTo-Json -Compress |
        dotnet user-secrets set --project $apiProject
} finally {
    $keyGenerator.Dispose()
    [Array]::Clear($keyBytes, 0, $keyBytes.Length)
}
```

### 3. Configure email delivery

Before registering new accounts, configure an SMTP service that supports STARTTLS on port 587. Keep credentials in User Secrets, not in `appsettings.json`:

```powershell
dotnet user-secrets set --project $apiProject 'Smtp:Host' 'smtp.example.com'
dotnet user-secrets set --project $apiProject 'Smtp:Port' '587'
dotnet user-secrets set --project $apiProject 'Smtp:From' 'TaskTracker+ <no-reply@example.com>'
dotnet user-secrets set --project $apiProject 'Smtp:Username' 'smtp-user'
dotnet user-secrets set --project $apiProject 'Smtp:Password' 'smtp-password'
```

Replace the sample values with your SMTP provider's details. Development verification and reset links use `http://localhost:4200`; set `Frontend:BaseUrl` to the public HTTPS frontend URL when deploying. New accounts are created only after the user approves the registration link. Password reset is available for accounts with a verified email address.

### 4. Apply the migrations

Install the Entity Framework Core CLI if `dotnet ef` is missing. Run the migration command in the same PowerShell session as the previous step.

```powershell
dotnet tool install --global dotnet-ef --version 10.0.0
dotnet ef database update --project $apiProject -- --environment Development
```

### 5. Start the API and frontend

1. In Visual Studio, select the **http** launch profile next to the run button and press **F5**. The API listens on `http://localhost:5032`.
2. Leave the API running. Start the frontend using the [VS Code setup guide](https://github.com/ErenErarslan322/TaskTrackerUI#run-in-vs-code).
3. Open `http://localhost:4200` and create an account.

If port `5032` is already in use, stop the other API instance and start the `http` profile again.

## Source layout

- `Controllers/` contains the authentication, teams, tasks, and notifications endpoints.
- `Data/` and `Migrations/` define the Entity Framework Core model and database schema.
- `Hubs/` handles SignalR connections and notification delivery.

The source folders are inside `TaskTrackerAPI/`. Build the solution with `dotnet build .\TaskTrackerAPI.slnx`.
