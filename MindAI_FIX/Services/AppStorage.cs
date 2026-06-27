using System.IO;
using System.Data;
using Microsoft.Data.SqlClient;
using MindAI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MindAI.Services;

public class AppStorage
{
    private User? _currentUser;
    private readonly CryptoService _crypto;
    private readonly string _connectionString;
    private bool _useCloudDatabase;
    public string DataFolder { get; }
    public string DatabasePath { get; }
    public string DatabaseInfo { get; private set; } = "";

    public AppStorage()
    {
        DataFolder = GetSecureDataFolder();
        Directory.CreateDirectory(DataFolder);
        DatabasePath = Path.Combine(DataFolder, "MindAI_Data.mdf");
        _crypto = new CryptoService(DataFolder);
        AppDomain.CurrentDomain.SetData("DataDirectory", DataFolder);

        _connectionString = LoadConnectionString();
        if (!_useCloudDatabase)
            EnsureDatabase();

        EnsureSchema();
        Seed();
    }


    public static string GetSecureDataFolder()
    {
        // Настоящие конфиги, токены, локальная БД и ключ шифрования хранятся НЕ в проекте,
        // а в профиле пользователя Windows. Так проект можно безопасно выкладывать в GitHub.
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "MindAI");
    }

    public static string GoogleOAuthPath => Path.Combine(GetSecureDataFolder(), "google_oauth.json");
    public static string CloudConfigPath => Path.Combine(GetSecureDataFolder(), "mindai_config.json");

    public object Session() => new { ok = true, user = SafeUser(_currentUser), db = DatabaseInfo };

    public object Login(string email, string password)
    {
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT TOP 1 * FROM Users WHERE Email=@Email", cn);
        cmd.Parameters.AddWithValue("@Email", email.Trim().ToLowerInvariant());
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new { ok = false, error = "Пользователь не найден." };
        var user = ReadUser(r);
        if (user.Status == UserStatus.Blocked) return new { ok = false, error = "Пользователь заблокирован." };
        if (!BCrypt.Net.BCrypt.Verify(password, user.PasswordHash)) return new { ok = false, error = "Неверный пароль." };
        _currentUser = user;
        r.Close();
        Exec("UPDATE Users SET LastLoginAt=SYSUTCDATETIME() WHERE Id=@Id", ("@Id", user.Id));
        Log("LOGIN", $"Вход: {user.Email}");
        return new { ok = true, user = SafeUser(user) };
    }

    public object LoginWithGoogle(string name, string email)
    {
        email = email.Trim().ToLowerInvariant();
        name = string.IsNullOrWhiteSpace(name) ? email : name.Trim();
        if (!email.Contains('@')) return new { ok = false, error = "Google не вернул правильный email." };

        using var cn = Open();
        using (var find = new SqlCommand("SELECT TOP 1 * FROM Users WHERE Email=@Email", cn))
        {
            find.Parameters.AddWithValue("@Email", email);
            using var r = find.ExecuteReader();
            if (r.Read())
            {
                var user = ReadUser(r);
                if (user.Status == UserStatus.Blocked) return new { ok = false, error = "Пользователь заблокирован." };
                _currentUser = user;
                r.Close();
                Exec("UPDATE Users SET LastLoginAt=SYSUTCDATETIME() WHERE Id=@Id", ("@Id", user.Id));
                Log("GOOGLE_LOGIN", $"Вход через Google: {email}");
                return new { ok = true, user = SafeUser(user) };
            }
        }

        using var cmd = new SqlCommand("INSERT INTO Users(Name,Email,PasswordHash,Role,Status,CreatedAt,LastLoginAt) OUTPUT INSERTED.Id VALUES(@Name,@Email,@PasswordHash,@Role,@Status,SYSUTCDATETIME(),SYSUTCDATETIME())", cn);
        cmd.Parameters.AddWithValue("@Name", name);
        cmd.Parameters.AddWithValue("@Email", email);
        cmd.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N") + "_google"));
        cmd.Parameters.AddWithValue("@Role", UserRole.User.ToString());
        cmd.Parameters.AddWithValue("@Status", UserStatus.Active.ToString());
        var id = (int)cmd.ExecuteScalar()!;
        _currentUser = new User { Id = id, Name = name, Email = email, Role = UserRole.User, Status = UserStatus.Active };
        Log("GOOGLE_REGISTER", $"Регистрация через Google: {email}");
        return new { ok = true, user = SafeUser(_currentUser) };
    }

    public object Register(string name, string email, string password)
    {
        email = email.Trim().ToLowerInvariant();
        if (name.Trim().Length < 2) return new { ok = false, error = "Введите имя." };
        if (!email.Contains('@')) return new { ok = false, error = "Введите правильный email." };
        if (password.Length < 6) return new { ok = false, error = "Пароль минимум 6 символов." };
        using var cn = Open();
        using (var check = new SqlCommand("SELECT COUNT(*) FROM Users WHERE Email=@Email", cn))
        {
            check.Parameters.AddWithValue("@Email", email);
            if ((int)check.ExecuteScalar()! > 0) return new { ok = false, error = "Такой email уже есть." };
        }
        using var cmd = new SqlCommand("INSERT INTO Users(Name,Email,PasswordHash,Role,Status,CreatedAt) OUTPUT INSERTED.Id VALUES(@Name,@Email,@PasswordHash,@Role,@Status,SYSUTCDATETIME())", cn);
        cmd.Parameters.AddWithValue("@Name", name.Trim());
        cmd.Parameters.AddWithValue("@Email", email);
        cmd.Parameters.AddWithValue("@PasswordHash", BCrypt.Net.BCrypt.HashPassword(password));
        cmd.Parameters.AddWithValue("@Role", UserRole.User.ToString());
        cmd.Parameters.AddWithValue("@Status", UserStatus.Active.ToString());
        var id = (int)cmd.ExecuteScalar()!;
        _currentUser = new User { Id = id, Name = name.Trim(), Email = email, Role = UserRole.User, Status = UserStatus.Active };
        Log("REGISTER", $"Регистрация: {email}");
        return new { ok = true, user = SafeUser(_currentUser) };
    }

    public object Logout() { _currentUser = null; return new { ok = true }; }

    public object GetMaps()
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        var maps = new List<MindMap>();
        using var cn = Open();
        using var cmd = new SqlCommand(@"
SELECT m.*,
       owner.Name AS OwnerName,
       updater.Name AS UpdatedByName,
       CASE WHEN m.UserId=@UserId THEN 'Owner' ELSE ISNULL(ms.AccessRole,'Viewer') END AS AccessRole
FROM MindMaps m
JOIN Users owner ON owner.Id=m.UserId
LEFT JOIN Users updater ON updater.Id=m.UpdatedByUserId
LEFT JOIN MapShares ms ON ms.MapId=m.Id AND ms.UserId=@UserId
WHERE m.UserId=@UserId OR ms.UserId=@UserId
ORDER BY m.UpdatedAt DESC", cn);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) maps.Add(ReadMap(r));
        return new { ok = true, maps };
    }

    public object CreateMap(string title)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        var map = new MindMap
        {
            UserId = _currentUser.Id,
            Title = string.IsNullOrWhiteSpace(title) ? "Новая mind-карта" : title.Trim(),
            Nodes = new List<MindNode> { new() { Label = string.IsNullOrWhiteSpace(title) ? "Главная тема" : title.Trim(), X = 560, Y = 330, IsRoot = true, Color = "#8B5CF6", Shape = "root" } },
            Edges = new List<MindEdge>(),
            Version = 1,
            UpdatedByUserId = _currentUser.Id,
            UpdatedByName = _currentUser.Name,
            OwnerName = _currentUser.Name,
            AccessRole = "Owner"
        };
        using var cn = Open();
        using var cmd = new SqlCommand(@"
INSERT INTO MindMaps(UserId,Title,Description,NodesJson,EdgesJson,IsFavourite,CreatedAt,UpdatedAt,Version,UpdatedByUserId)
OUTPUT INSERTED.Id
VALUES(@UserId,@Title,@Description,@Nodes,@Edges,0,SYSUTCDATETIME(),SYSUTCDATETIME(),1,@UserId)", cn);
        FillMapParams(cmd, map);
        map.Id = (int)cmd.ExecuteScalar()!;
        Log("CREATE_MAP", map.Title);
        AddMapChange(map.Id, "CREATE", 1);
        return new { ok = true, map };
    }

    public object SaveMap(MindMap map)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        map.UpdatedAt = DateTime.Now;
        using var cn = Open();

        if (!CanEditMap(cn, map.Id, _currentUser.Id))
            return new { ok = false, error = "Нет прав на редактирование этой карты или карта не найдена." };

        var currentVersion = ScalarInt(cn, "SELECT ISNULL(Version,1) FROM MindMaps WHERE Id=@Id", ("@Id", map.Id));
        var clientVersion = map.Version <= 0 ? currentVersion : map.Version;
        if (clientVersion < currentVersion)
        {
            var fresh = ReadMapById(cn, map.Id, _currentUser.Id);
            return new { ok = false, conflict = true, error = "Карту уже изменил другой участник. Откройте свежую версию и повторите правку.", map = fresh };
        }

        using var cmd = new SqlCommand(@"
UPDATE MindMaps
SET Title=@Title,
    Description=@Description,
    NodesJson=@Nodes,
    EdgesJson=@Edges,
    IsFavourite=@IsFavourite,
    UpdatedAt=SYSUTCDATETIME(),
    UpdatedByUserId=@CurrentUserId,
    Version=ISNULL(Version,1)+1
OUTPUT INSERTED.UserId, INSERTED.Version
WHERE Id=@Id", cn);
        cmd.Parameters.AddWithValue("@Title", map.Title);
        cmd.Parameters.AddWithValue("@Description", map.Description ?? "");
        cmd.Parameters.AddWithValue("@Nodes", JsonConvert.SerializeObject(map.Nodes));
        cmd.Parameters.AddWithValue("@Edges", JsonConvert.SerializeObject(map.Edges));
        cmd.Parameters.AddWithValue("@IsFavourite", map.IsFavourite);
        cmd.Parameters.AddWithValue("@Id", map.Id);
        cmd.Parameters.AddWithValue("@CurrentUserId", _currentUser.Id);

        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new { ok = false, error = "Карта не найдена." };
        map.UserId = r.GetInt32(0);
        map.Version = r.GetInt32(1);
        map.UpdatedByUserId = _currentUser.Id;
        map.UpdatedByName = _currentUser.Name;
        map.AccessRole = map.UserId == _currentUser.Id ? "Owner" : "Editor";
        r.Close();
        Log("SAVE_MAP", $"{map.Title} v{map.Version}");
        AddMapChange(map.Id, "SAVE", map.Version);
        return new { ok = true, map };
    }

    public object DeleteMap(int id)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        var rows = ExecRows("DELETE FROM MindMaps WHERE Id=@Id AND UserId=@UserId", ("@Id", id), ("@UserId", _currentUser.Id));
        if (rows == 0) return new { ok = false, error = "Удалять карту может только владелец." };
        Log("DELETE_MAP", id.ToString());
        return new { ok = true };
    }

    public (string ApiKey, string Model) AiSettingsRaw()
    {
        var encrypted = GetSetting("GeminiApiKey");
        return (_crypto.Decrypt(encrypted), GetSetting("GeminiModel", "gemini-2.5-flash-lite"));
    }

    public object GetAiSettings()
    {
        var raw = AiSettingsRaw();
        return new { ok = true, hasKey = !string.IsNullOrWhiteSpace(raw.ApiKey), apiKey = Mask(raw.ApiKey), model = raw.Model, db = DatabaseInfo, key = _crypto.KeyFilePath };
    }

    public object SaveAiSettings(string apiKey, string model)
    {
        var old = AiSettingsRaw().ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey)) apiKey = old;
        SetSetting("GeminiApiKey", _crypto.Encrypt(apiKey.Trim()));
        SetSetting("GeminiModel", string.IsNullOrWhiteSpace(model) ? "gemini-2.5-flash" : model.Trim());
        Log("SAVE_AI_SETTINGS", "Gemini settings");
        return GetAiSettings();
    }

    public object GetUsers()
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Доступ только для администратора." };
        var users = new List<object>();
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT Id,Name,Email,Role,Status,CreatedAt,LastLoginAt FROM Users ORDER BY Id", cn);
        using var r = cmd.ExecuteReader();
        while (r.Read()) users.Add(new { Id = r.GetInt32(0), Name = r.GetString(1), Email = r.GetString(2), Role = r.GetString(3), Status = r.GetString(4), CreatedAt = r.GetDateTime(5), LastLoginAt = r.IsDBNull(6) ? (DateTime?)null : r.GetDateTime(6) });
        return new { ok = true, users };
    }

    public object GetStats()
    {
        using var cn = Open();
        int maps = ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps");
        int users = ScalarInt(cn, "SELECT COUNT(*) FROM Users");
        int logs = ScalarInt(cn, "SELECT COUNT(*) FROM ActivityLogs");
        return new { ok = true, users, maps, logs, database = DatabaseInfo, securityKey = _crypto.KeyFilePath };
    }

    public void SaveImportedFile(string fileName, string mime, string text)
    {
        if (_currentUser == null) return;
        Exec("INSERT INTO ImportedFiles(UserId,FileName,MimeType,ExtractedText,CreatedAt) VALUES(@UserId,@FileName,@Mime,@Text,SYSUTCDATETIME())",
            ("@UserId", _currentUser.Id), ("@FileName", fileName), ("@Mime", mime), ("@Text", text.Length > 150000 ? text[..150000] : text));
    }

    private static void FillMapParams(SqlCommand cmd, MindMap map)
    {
        cmd.Parameters.AddWithValue("@UserId", map.UserId);
        cmd.Parameters.AddWithValue("@Title", map.Title);
        cmd.Parameters.AddWithValue("@Description", map.Description ?? "");
        cmd.Parameters.AddWithValue("@Nodes", JsonConvert.SerializeObject(map.Nodes));
        cmd.Parameters.AddWithValue("@Edges", JsonConvert.SerializeObject(map.Edges));
        cmd.Parameters.AddWithValue("@IsFavourite", map.IsFavourite);
    }


    private static void TryCreateCloudConfigTemplate(string configPath)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
            if (!File.Exists(configPath))
            {
                File.WriteAllText(configPath,
                    "{\n" +
                    "  \"ConnectionStrings\": {\n" +
                    "    \"MindAI\": \"Server=tcp:YOUR_SERVER.database.windows.net,1433;Initial Catalog=MindAI;User ID=YOUR_LOGIN;Password=YOUR_PASSWORD;Encrypt=True;TrustServerCertificate=False;Connection Timeout=30;MultipleActiveResultSets=True;\"\n" +
                    "  }\n" +
                    "}\n");
            }
        }
        catch
        {
            // Шаблон не критичен.
        }
    }

    private string LoadConnectionString()
    {
        // 1) Облачную строку можно задать через переменную среды Windows: MINDAI_CONNECTION_STRING
        var env = Environment.GetEnvironmentVariable("MINDAI_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(env))
        {
            _useCloudDatabase = true;
            DatabaseInfo = "Cloud SQL Server / Azure SQL";
            return env;
        }

        // 2) Или через защищённый файл пользователя:
        // %LOCALAPPDATA%\MindAI\mindai_config.json
        // ВАЖНО: не публикуйте этот файл с настоящим паролем в GitHub.
        var configPath = CloudConfigPath;
        if (File.Exists(configPath))
        {
            try
            {
                var json = JObject.Parse(File.ReadAllText(configPath));
                var conn = json["ConnectionStrings"]?["MindAI"]?.ToString();
                if (!string.IsNullOrWhiteSpace(conn) && !conn.Contains("YOUR_PASSWORD", StringComparison.OrdinalIgnoreCase))
                {
                    _useCloudDatabase = true;
                    DatabaseInfo = "Cloud SQL Server / Azure SQL";
                    return conn;
                }
            }
            catch
            {
                // Если конфиг повреждён, программа запустится на локальной базе.
            }
        }
        else
        {
            TryCreateCloudConfigTemplate(configPath);
        }

        // 3) Резервный вариант — старая локальная база LocalDB.
        _useCloudDatabase = false;
        DatabaseInfo = DatabasePath;
        return $"Data Source=(LocalDB)\\MSSQLLocalDB;AttachDbFilename={DatabasePath};Integrated Security=True;Connect Timeout=30;MultipleActiveResultSets=True;TrustServerCertificate=True";
    }

    private void EnsureDatabase()
    {
        if (File.Exists(DatabasePath)) return;
        using var cn = new SqlConnection("Data Source=(LocalDB)\\MSSQLLocalDB;Integrated Security=True;Connect Timeout=30;TrustServerCertificate=True");
        cn.Open();
        var dbName = "MindAI_" + Math.Abs(DatabasePath.GetHashCode());
        using var cmd = new SqlCommand($"CREATE DATABASE [{dbName}] ON (NAME=N'MindAI_Data', FILENAME=N'{DatabasePath.Replace("'", "''")}') LOG ON (NAME=N'MindAI_Data_log', FILENAME=N'{Path.Combine(DataFolder, "MindAI_Data_log.ldf").Replace("'", "''")}')", cn);
        cmd.ExecuteNonQuery();
    }

    private void EnsureSchema()
    {
        using var cn = Open();
        var sql = """
IF OBJECT_ID('Users','U') IS NULL
CREATE TABLE Users(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 Name NVARCHAR(120) NOT NULL,
 Email NVARCHAR(160) NOT NULL UNIQUE,
 PasswordHash NVARCHAR(300) NOT NULL,
 Role NVARCHAR(30) NOT NULL,
 Status NVARCHAR(30) NOT NULL,
 CreatedAt DATETIME2 NOT NULL,
 LastLoginAt DATETIME2 NULL
);
IF OBJECT_ID('MindMaps','U') IS NULL
CREATE TABLE MindMaps(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 UserId INT NOT NULL FOREIGN KEY REFERENCES Users(Id) ON DELETE NO ACTION,
 Title NVARCHAR(220) NOT NULL,
 Description NVARCHAR(MAX) NOT NULL,
 NodesJson NVARCHAR(MAX) NOT NULL,
 EdgesJson NVARCHAR(MAX) NOT NULL,
 IsFavourite BIT NOT NULL DEFAULT 0,
 CreatedAt DATETIME2 NOT NULL,
 UpdatedAt DATETIME2 NOT NULL
);
IF OBJECT_ID('Settings','U') IS NULL
CREATE TABLE Settings([Key] NVARCHAR(120) NOT NULL PRIMARY KEY, [Value] NVARCHAR(MAX) NOT NULL);
IF OBJECT_ID('ImportedFiles','U') IS NULL
CREATE TABLE ImportedFiles(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 UserId INT NULL,
 FileName NVARCHAR(260) NOT NULL,
 MimeType NVARCHAR(120) NOT NULL,
 ExtractedText NVARCHAR(MAX) NOT NULL,
 CreatedAt DATETIME2 NOT NULL
);
IF OBJECT_ID('ActivityLogs','U') IS NULL
CREATE TABLE ActivityLogs(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 UserId INT NULL,
 Action NVARCHAR(80) NOT NULL,
 Details NVARCHAR(MAX) NOT NULL,
 CreatedAt DATETIME2 NOT NULL
);
""";
        using var cmd = new SqlCommand(sql, cn);
        cmd.ExecuteNonQuery();
    }

    private void Seed()
    {
        using var cn = Open();
        if (ScalarInt(cn, "SELECT COUNT(*) FROM Users") > 0) return;
        Exec("INSERT INTO Users(Name,Email,PasswordHash,Role,Status,CreatedAt) VALUES(@Name,@Email,@Hash,@Role,@Status,SYSUTCDATETIME())",
            ("@Name", "Администратор"), ("@Email", "admin@mindai.ru"), ("@Hash", BCrypt.Net.BCrypt.HashPassword("admin123")), ("@Role", "Admin"), ("@Status", "Active"));
        Exec("INSERT INTO Users(Name,Email,PasswordHash,Role,Status,CreatedAt) VALUES(@Name,@Email,@Hash,@Role,@Status,SYSUTCDATETIME())",
            ("@Name", "Пользователь"), ("@Email", "user@mindai.ru"), ("@Hash", BCrypt.Net.BCrypt.HashPassword("user123")), ("@Role", "User"), ("@Status", "Active"));
        SetSetting("GeminiModel", "gemini-2.5-flash-lite");
    }

    private SqlConnection Open() { var cn = new SqlConnection(_connectionString); cn.Open(); return cn; }
    private static int ScalarInt(SqlConnection cn, string sql) { using var cmd = new SqlCommand(sql, cn); return Convert.ToInt32(cmd.ExecuteScalar()); }

    private void Exec(string sql, params (string Name, object? Value)[] p)
    {
        using var cn = Open();
        using var cmd = new SqlCommand(sql, cn);
        foreach (var x in p) cmd.Parameters.AddWithValue(x.Name, x.Value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private int ExecRows(string sql, params (string Name, object? Value)[] p)
    {
        using var cn = Open();
        using var cmd = new SqlCommand(sql, cn);
        foreach (var x in p) cmd.Parameters.AddWithValue(x.Name, x.Value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private string GetSetting(string key, string def = "")
    {
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT [Value] FROM Settings WHERE [Key]=@Key", cn);
        cmd.Parameters.AddWithValue("@Key", key);
        return cmd.ExecuteScalar()?.ToString() ?? def;
    }

    private void SetSetting(string key, string value)
    {
        Exec("MERGE Settings AS t USING (SELECT @Key AS [Key], @Value AS [Value]) AS s ON t.[Key]=s.[Key] WHEN MATCHED THEN UPDATE SET [Value]=s.[Value] WHEN NOT MATCHED THEN INSERT([Key],[Value]) VALUES(s.[Key],s.[Value]);", ("@Key", key), ("@Value", value));
    }

    private void Log(string action, string details)
    {
        try { Exec("INSERT INTO ActivityLogs(UserId,Action,Details,CreatedAt) VALUES(@UserId,@Action,@Details,SYSUTCDATETIME())", ("@UserId", _currentUser?.Id), ("@Action", action), ("@Details", details)); } catch { }
    }

    private static MindMap ReadMap(SqlDataReader r) => new()
    {
        Id = (int)r["Id"], UserId = (int)r["UserId"], Title = (string)r["Title"], Description = (string)r["Description"],
        Nodes = JsonConvert.DeserializeObject<List<MindNode>>((string)r["NodesJson"]) ?? new(),
        Edges = JsonConvert.DeserializeObject<List<MindEdge>>((string)r["EdgesJson"]) ?? new(),
        IsFavourite = (bool)r["IsFavourite"], CreatedAt = (DateTime)r["CreatedAt"], UpdatedAt = (DateTime)r["UpdatedAt"],
        OwnerName = HasColumn(r, "OwnerName") && r["OwnerName"] != DBNull.Value ? (string)r["OwnerName"] : "",
        AccessRole = HasColumn(r, "AccessRole") && r["AccessRole"] != DBNull.Value ? (string)r["AccessRole"] : "Owner",
        Version = HasColumn(r, "Version") && r["Version"] != DBNull.Value ? Convert.ToInt32(r["Version"]) : 1,
        UpdatedByUserId = HasColumn(r, "UpdatedByUserId") && r["UpdatedByUserId"] != DBNull.Value ? Convert.ToInt32(r["UpdatedByUserId"]) : null,
        UpdatedByName = HasColumn(r, "UpdatedByName") && r["UpdatedByName"] != DBNull.Value ? (string)r["UpdatedByName"] : ""
    };

    private static bool HasColumn(SqlDataReader r, string name)
    {
        for (int i = 0; i < r.FieldCount; i++)
            if (string.Equals(r.GetName(i), name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static User ReadUser(SqlDataReader r) => new()
    {
        Id = (int)r["Id"], Name = (string)r["Name"], Email = (string)r["Email"], PasswordHash = (string)r["PasswordHash"],
        Role = Enum.Parse<UserRole>((string)r["Role"]), Status = Enum.Parse<UserStatus>((string)r["Status"]), CreatedAt = (DateTime)r["CreatedAt"], LastLoginAt = r["LastLoginAt"] == DBNull.Value ? (DateTime?)null : (DateTime)r["LastLoginAt"]
    };

    private static object? SafeUser(User? u) => u == null ? null : new { u.Id, u.Name, u.Email, Role = u.Role.ToString(), Status = u.Status.ToString(), u.CreatedAt, u.LastLoginAt };
    private static string Mask(string key) => string.IsNullOrWhiteSpace(key) ? "" : key[..Math.Min(6, key.Length)] + "••••" + key[^Math.Min(4, key.Length)..];

    // ══════════════════════════════════════════════════════════
    //  ПРОФИЛЬ ПОЛЬЗОВАТЕЛЯ
    // ══════════════════════════════════════════════════════════

    public object GetUserProfile()
    {
        if (_currentUser == null) return new { ok = false, error = "Не авторизован." };
        using var cn = Open();
        int mapsCount = ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps WHERE UserId=@Id", ("@Id", _currentUser.Id));
        int aiCount   = ScalarInt(cn, "SELECT COUNT(*) FROM ActivityLogs WHERE UserId=@Id AND Action LIKE 'GENERATE%'", ("@Id", _currentUser.Id));
        return new { ok = true, id = _currentUser.Id, name = _currentUser.Name, email = _currentUser.Email,
            role = _currentUser.Role.ToString(), createdAt = _currentUser.CreatedAt,
            lastLoginAt = _currentUser.LastLoginAt, mapsCount, aiCount };
    }

    public object UpdateProfile(string name, string email)
    {
        if (_currentUser == null) return new { ok = false, error = "Не авторизован." };
        if (name.Trim().Length < 2) return new { ok = false, error = "Имя слишком короткое." };
        if (!email.Contains('@'))   return new { ok = false, error = "Некорректный email." };
        email = email.Trim().ToLowerInvariant();
        using var cn = Open();
        using (var chk = new SqlCommand("SELECT COUNT(*) FROM Users WHERE Email=@Email AND Id<>@Id", cn))
        {
            chk.Parameters.AddWithValue("@Email", email);
            chk.Parameters.AddWithValue("@Id", _currentUser.Id);
            if ((int)chk.ExecuteScalar()! > 0) return new { ok = false, error = "Email уже используется." };
        }
        Exec("UPDATE Users SET Name=@Name,Email=@Email WHERE Id=@Id",
            ("@Name", name.Trim()), ("@Email", email), ("@Id", _currentUser.Id));
        _currentUser.Name = name.Trim(); _currentUser.Email = email;
        Log("UPDATE_PROFILE", $"Профиль обновлён: {email}");
        return new { ok = true };
    }

    public object ChangePassword(string oldPassword, string newPassword)
    {
        if (_currentUser == null) return new { ok = false, error = "Не авторизован." };
        if (newPassword.Length < 6) return new { ok = false, error = "Новый пароль минимум 6 символов." };
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT PasswordHash FROM Users WHERE Id=@Id", cn);
        cmd.Parameters.AddWithValue("@Id", _currentUser.Id);
        var hash = cmd.ExecuteScalar()?.ToString() ?? "";
        if (!BCrypt.Net.BCrypt.Verify(oldPassword, hash)) return new { ok = false, error = "Текущий пароль неверный." };
        Exec("UPDATE Users SET PasswordHash=@Hash WHERE Id=@Id",
            ("@Hash", BCrypt.Net.BCrypt.HashPassword(newPassword)), ("@Id", _currentUser.Id));
        Log("CHANGE_PASSWORD", "Пароль изменён");
        return new { ok = true };
    }

    public object ExportAllMaps()
    {
        if (_currentUser == null) return new { ok = false, error = "Не авторизован." };
        var maps = new List<MindMap>();
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT * FROM MindMaps WHERE UserId=@UserId", cn);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) maps.Add(ReadMap(r));
        var json = JsonConvert.SerializeObject(maps, Formatting.Indented);
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dir = Path.Combine(string.IsNullOrEmpty(desktop) ? DataFolder : desktop, "MindAI_Exports");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"все_карты_{DateTime.Now:yyyyMMdd_HHmm}.json");
        File.WriteAllText(path, json, System.Text.Encoding.UTF8);
        Log("EXPORT_ALL", $"Экспорт {maps.Count} карт");
        return new { ok = true, path, count = maps.Count };
    }

    // ══════════════════════════════════════════════════════════
    //  AI ИСТОРИЯ
    // ══════════════════════════════════════════════════════════

    public object SaveAiHistory(string query, string result)
    {
        if (_currentUser == null) return new { ok = false };
        EnsureAiHistoryTable();
        Exec("INSERT INTO AiHistory(UserId,Query,Result,CreatedAt) VALUES(@UserId,@Query,@Result,SYSUTCDATETIME())",
            ("@UserId", _currentUser.Id),
            ("@Query",  query.Length  > 2000 ? query[..2000]  : query),
            ("@Result", result.Length > 8000 ? result[..8000] : result));
        return new { ok = true };
    }

    public object GetAiHistory()
    {
        if (_currentUser == null) return new { ok = false, error = "Не авторизован." };
        EnsureAiHistoryTable();
        var rows = new List<object>();
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT TOP 50 Id,Query,Result,CreatedAt FROM AiHistory WHERE UserId=@Id ORDER BY CreatedAt DESC", cn);
        cmd.Parameters.AddWithValue("@Id", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows.Add(new { id = r.GetInt32(0), query = r.GetString(1), result = r.GetString(2), createdAt = r.GetDateTime(3).ToString("dd.MM.yy HH:mm") });
        return new { ok = true, history = rows };
    }

    public object DeleteAiHistory(int id)
    {
        if (_currentUser == null) return new { ok = false };
        EnsureAiHistoryTable();
        Exec("DELETE FROM AiHistory WHERE Id=@Id AND UserId=@UserId", ("@Id", id), ("@UserId", _currentUser.Id));
        return new { ok = true };
    }

    // ══════════════════════════════════════════════════════════
    //  НАПОМИНАНИЯ
    // ══════════════════════════════════════════════════════════

    public object GetReminders()
    {
        if (_currentUser == null) return new { ok = false };
        EnsureRemindersTable();
        var rows = new List<object>();
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT Id,Text,RemindAt,IsDone FROM Reminders WHERE UserId=@Id ORDER BY IsDone,RemindAt", cn);
        cmd.Parameters.AddWithValue("@Id", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows.Add(new { id = r.GetInt32(0), text = r.GetString(1), remindAt = r.GetDateTime(2).ToString("dd.MM.yyyy HH:mm"), isDone = r.GetBoolean(3) });
        return new { ok = true, reminders = rows };
    }

    public object SaveReminder(string text, string remindAt)
    {
        if (_currentUser == null) return new { ok = false };
        EnsureRemindersTable();
        if (string.IsNullOrWhiteSpace(text)) return new { ok = false, error = "Текст пустой." };
        if (!DateTime.TryParse(remindAt, out var dt)) return new { ok = false, error = "Неверная дата." };
        using var cn = Open();
        using var cmd = new SqlCommand("INSERT INTO Reminders(UserId,Text,RemindAt,IsDone,CreatedAt) OUTPUT INSERTED.Id VALUES(@UserId,@Text,@RemindAt,0,SYSUTCDATETIME())", cn);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        cmd.Parameters.AddWithValue("@Text",   text.Trim());
        cmd.Parameters.AddWithValue("@RemindAt", dt);
        int id = (int)cmd.ExecuteScalar()!;
        return new { ok = true, id };
    }

    public object ToggleReminder(int id)
    {
        if (_currentUser == null) return new { ok = false };
        Exec("UPDATE Reminders SET IsDone=~IsDone WHERE Id=@Id AND UserId=@UserId", ("@Id", id), ("@UserId", _currentUser.Id));
        return new { ok = true };
    }

    public object DeleteReminder(int id)
    {
        if (_currentUser == null) return new { ok = false };
        Exec("DELETE FROM Reminders WHERE Id=@Id AND UserId=@UserId", ("@Id", id), ("@UserId", _currentUser.Id));
        return new { ok = true };
    }

    // ══════════════════════════════════════════════════════════
    //  ADMIN — расширенные методы
    // ══════════════════════════════════════════════════════════

    public object GetAdminStats()
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        using var cn = Open();
        int users = ScalarInt(cn, "SELECT COUNT(*) FROM Users");
        int maps  = ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps");
        int logs  = ScalarInt(cn, "SELECT COUNT(*) FROM ActivityLogs");
        var daily = new List<object>();
        using (var cmd = new SqlCommand(@"SELECT CAST(CreatedAt AS DATE) as Day, COUNT(*) as Cnt FROM ActivityLogs WHERE CreatedAt >= DATEADD(DAY,-13,CAST(GETDATE() AS DATE)) GROUP BY CAST(CreatedAt AS DATE) ORDER BY Day", cn))
        using (var r = cmd.ExecuteReader())
            while (r.Read()) daily.Add(new { day = r.GetDateTime(0).ToString("dd.MM"), cnt = r.GetInt32(1) });
        return new { ok = true, users, maps, logs, daily };
    }

    public object SetUserRole(int targetId, string role)
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        if (targetId == _currentUser.Id) return new { ok = false, error = "Нельзя изменить себя." };
        if (!Enum.TryParse<UserRole>(role, true, out _)) return new { ok = false, error = "Неверная роль." };
        Exec("UPDATE Users SET Role=@Role WHERE Id=@Id", ("@Role", role), ("@Id", targetId));
        Log("SET_ROLE", $"Роль {targetId}→{role}");
        return new { ok = true };
    }

    public object SetUserStatus(int targetId, string status)
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        if (targetId == _currentUser.Id) return new { ok = false, error = "Нельзя изменить себя." };
        if (!Enum.TryParse<UserStatus>(status, true, out _)) return new { ok = false, error = "Неверный статус." };
        Exec("UPDATE Users SET Status=@Status WHERE Id=@Id", ("@Status", status), ("@Id", targetId));
        Log("SET_STATUS", $"Статус {targetId}→{status}");
        return new { ok = true };
    }

    public object GetUserMapsAdmin(int targetId)
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        var maps = new List<object>();
        using var cn = Open();
        using var cmd = new SqlCommand("SELECT Id,Title,UpdatedAt FROM MindMaps WHERE UserId=@UserId ORDER BY UpdatedAt DESC", cn);
        cmd.Parameters.AddWithValue("@UserId", targetId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) maps.Add(new { id = r.GetInt32(0), title = r.GetString(1), updatedAt = r.GetDateTime(2).ToString("dd.MM.yy HH:mm") });
        return new { ok = true, maps };
    }

    public object GetLogs(int filterUserId, string dateFrom, string dateTo)
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        var rows = new List<object>();
        using var cn = Open();
        var sql = "SELECT TOP 200 l.Id,l.UserId,ISNULL(u.Name,'—') as Name,ISNULL(u.Email,'—') as Email,l.Action,l.Details,l.CreatedAt FROM ActivityLogs l LEFT JOIN Users u ON l.UserId=u.Id WHERE 1=1";
        if (filterUserId > 0) sql += " AND l.UserId=@Uid";
        if (!string.IsNullOrEmpty(dateFrom)) sql += " AND l.CreatedAt>=@From";
        if (!string.IsNullOrEmpty(dateTo))   sql += " AND l.CreatedAt<@To";
        sql += " ORDER BY l.CreatedAt DESC";
        using var cmd = new SqlCommand(sql, cn);
        if (filterUserId > 0) cmd.Parameters.AddWithValue("@Uid", filterUserId);
        if (!string.IsNullOrEmpty(dateFrom)) cmd.Parameters.AddWithValue("@From", DateTime.Parse(dateFrom));
        if (!string.IsNullOrEmpty(dateTo))   cmd.Parameters.AddWithValue("@To",   DateTime.Parse(dateTo).AddDays(1));
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows.Add(new { id = r.GetInt32(0), userId = r.IsDBNull(1)?0:r.GetInt32(1), name = r.GetString(2), email = r.GetString(3), action = r.GetString(4), details = r.GetString(5), date = r.GetDateTime(6).ToString("dd.MM.yy HH:mm") });
        return new { ok = true, logs = rows };
    }

    public object BackupDatabase()
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        var backupDir = Path.Combine(DataFolder, "Backups");
        Directory.CreateDirectory(backupDir);
        var bkPath = Path.Combine(backupDir, $"MindAI_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.bak");
        using var cn = Open();
        var dbName = new SqlCommand("SELECT DB_NAME()", cn).ExecuteScalar()!.ToString();
        using var cmd = new SqlCommand($"BACKUP DATABASE [{dbName}] TO DISK=@Path WITH FORMAT,INIT", cn);
        cmd.CommandTimeout = 120;
        cmd.Parameters.AddWithValue("@Path", bkPath);
        cmd.ExecuteNonQuery();
        Log("BACKUP", bkPath);
        return new { ok = true, path = bkPath };
    }

    public object GetQuotas(int userId)
    {
        if (_currentUser?.Role != UserRole.Admin && _currentUser?.Id != userId) return new { ok = false, error = "Нет прав." };
        EnsureQuotasTable();
        using var cn = Open();
        int mapLimit = 50, nodeLimit = 500;
        using (var cmd = new SqlCommand("SELECT MapLimit,NodeLimit FROM Quotas WHERE UserId=@Id", cn))
        {
            cmd.Parameters.AddWithValue("@Id", userId);
            using var r = cmd.ExecuteReader();
            if (r.Read()) { mapLimit = r.GetInt32(0); nodeLimit = r.GetInt32(1); }
        }
        int mapsUsed = ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps WHERE UserId=@Id", ("@Id", userId));
        return new { ok = true, mapLimit, nodeLimit, mapsUsed };
    }

    public object SetQuota(int userId, int mapLimit, int nodeLimit)
    {
        if (_currentUser?.Role != UserRole.Admin) return new { ok = false, error = "Нет прав." };
        EnsureQuotasTable();
        Exec("MERGE Quotas AS t USING (SELECT @UserId AS UserId) AS s ON t.UserId=s.UserId WHEN MATCHED THEN UPDATE SET MapLimit=@MapLimit,NodeLimit=@NodeLimit WHEN NOT MATCHED THEN INSERT(UserId,MapLimit,NodeLimit) VALUES(@UserId,@MapLimit,@NodeLimit);",
            ("@UserId", userId), ("@MapLimit", mapLimit), ("@NodeLimit", nodeLimit));
        Log("SET_QUOTA", $"Квота userId={userId}: карт={mapLimit},узлов={nodeLimit}");
        return new { ok = true };
    }


    // ══════════════════════════════════════════════════════════
    //  СОВМЕСТНОЕ РЕДАКТИРОВАНИЕ КАРТ
    // ══════════════════════════════════════════════════════════

    public object ShareMap(int mapId, string email, string accessRole)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        email = (email ?? "").Trim().ToLowerInvariant();
        accessRole = string.Equals(accessRole, "Viewer", StringComparison.OrdinalIgnoreCase) ? "Viewer" : "Editor";
        if (!email.Contains('@')) return new { ok = false, error = "Введите email пользователя Google." };

        using var cn = Open();
        if (ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps WHERE Id=@Id AND UserId=@UserId", ("@Id", mapId), ("@UserId", _currentUser.Id)) == 0)
            return new { ok = false, error = "Делиться картой может только владелец." };

        int targetId;
        using (var find = new SqlCommand("SELECT TOP 1 Id FROM Users WHERE Email=@Email", cn))
        {
            find.Parameters.AddWithValue("@Email", email);
            var val = find.ExecuteScalar();
            if (val == null) return new { ok = false, error = "Пользователь с таким email ещё не входил в MindAI через Google/аккаунт." };
            targetId = Convert.ToInt32(val);
        }
        if (targetId == _currentUser.Id) return new { ok = false, error = "Владелец уже имеет полный доступ." };

        Exec(@"MERGE MapShares AS t
USING (SELECT @MapId AS MapId, @UserId AS UserId) AS s
ON t.MapId=s.MapId AND t.UserId=s.UserId
WHEN MATCHED THEN UPDATE SET AccessRole=@AccessRole, CreatedByUserId=@OwnerId, CreatedAt=SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT(MapId,UserId,AccessRole,CreatedByUserId,CreatedAt) VALUES(@MapId,@UserId,@AccessRole,@OwnerId,SYSUTCDATETIME());",
            ("@MapId", mapId), ("@UserId", targetId), ("@AccessRole", accessRole), ("@OwnerId", _currentUser.Id));
        Log("SHARE_MAP", $"map={mapId}, user={email}, role={accessRole}");
        return new { ok = true };
    }

    public object RevokeMapAccess(int mapId, int userId)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        using var cn = Open();
        if (ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps WHERE Id=@Id AND UserId=@UserId", ("@Id", mapId), ("@UserId", _currentUser.Id)) == 0)
            return new { ok = false, error = "Убирать доступ может только владелец." };
        Exec("DELETE FROM MapShares WHERE MapId=@MapId AND UserId=@UserId", ("@MapId", mapId), ("@UserId", userId));
        Log("REVOKE_MAP", $"map={mapId}, userId={userId}");
        return new { ok = true };
    }

    public object GetMapCollaborators(int mapId)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        using var cn = Open();
        if (!CanReadMap(cn, mapId, _currentUser.Id)) return new { ok = false, error = "Нет доступа к карте." };
        var rows = new List<object>();
        using var cmd = new SqlCommand(@"
SELECT u.Id,u.Name,u.Email,'Owner' AS AccessRole,1 AS SortOrder FROM MindMaps m JOIN Users u ON u.Id=m.UserId WHERE m.Id=@MapId
UNION ALL
SELECT u.Id,u.Name,u.Email,ms.AccessRole,2 AS SortOrder FROM MapShares ms JOIN Users u ON u.Id=ms.UserId WHERE ms.MapId=@MapId
ORDER BY SortOrder, Name", cn);
        cmd.Parameters.AddWithValue("@MapId", mapId);
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows.Add(new { id = r.GetInt32(0), name = r.GetString(1), email = r.GetString(2), accessRole = r.GetString(3) });
        return new { ok = true, collaborators = rows };
    }

    public object GetMapUpdates(int mapId, int knownVersion)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        using var cn = Open();
        if (!CanReadMap(cn, mapId, _currentUser.Id)) return new { ok = false, error = "Нет доступа к карте." };
        using var cmd = new SqlCommand(@"
SELECT m.*, owner.Name AS OwnerName, updater.Name AS UpdatedByName,
       CASE WHEN m.UserId=@UserId THEN 'Owner' ELSE ISNULL(ms.AccessRole,'Viewer') END AS AccessRole
FROM MindMaps m
JOIN Users owner ON owner.Id=m.UserId
LEFT JOIN Users updater ON updater.Id=m.UpdatedByUserId
LEFT JOIN MapShares ms ON ms.MapId=m.Id AND ms.UserId=@UserId
WHERE m.Id=@MapId AND ISNULL(m.Version,1)>@KnownVersion", cn);
        cmd.Parameters.AddWithValue("@MapId", mapId);
        cmd.Parameters.AddWithValue("@KnownVersion", knownVersion);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return new { ok = true, changed = false };
        var map = ReadMap(r);
        return new { ok = true, changed = true, map };
    }


    public object UpdatePresence(int mapId, double? x, double? y, string nodeId, string action)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        using var cn = Open();
        if (!CanReadMap(cn, mapId, _currentUser.Id)) return new { ok = false, error = "Нет доступа к карте." };
        nodeId = string.IsNullOrWhiteSpace(nodeId) ? "" : nodeId.Trim();
        action = string.IsNullOrWhiteSpace(action) ? "смотрит карту" : action.Trim();
        if (action.Length > 80) action = action[..80];

        using var cmd = new SqlCommand(@"
MERGE MapPresence AS t
USING (SELECT @MapId AS MapId, @UserId AS UserId) AS s
ON t.MapId=s.MapId AND t.UserId=s.UserId
WHEN MATCHED THEN UPDATE SET X=@X, Y=@Y, NodeId=@NodeId, Action=@Action, UpdatedAt=SYSUTCDATETIME()
WHEN NOT MATCHED THEN INSERT(MapId,UserId,X,Y,NodeId,Action,UpdatedAt) VALUES(@MapId,@UserId,@X,@Y,@NodeId,@Action,SYSUTCDATETIME());", cn);
        cmd.Parameters.AddWithValue("@MapId", mapId);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        cmd.Parameters.AddWithValue("@X", x.HasValue ? (object)x.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@Y", y.HasValue ? (object)y.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("@NodeId", nodeId);
        cmd.Parameters.AddWithValue("@Action", action);
        cmd.ExecuteNonQuery();
        return new { ok = true };
    }

    public object GetPresence(int mapId)
    {
        if (_currentUser == null) return new { ok = false, error = "Войдите в аккаунт." };
        EnsureCollaborationSchema();
        using var cn = Open();
        if (!CanReadMap(cn, mapId, _currentUser.Id)) return new { ok = false, error = "Нет доступа к карте." };
        var rows = new List<object>();
        using var cmd = new SqlCommand(@"
SELECT p.UserId,u.Name,u.Email,p.X,p.Y,p.NodeId,p.Action,p.UpdatedAt
FROM MapPresence p
JOIN Users u ON u.Id=p.UserId
WHERE p.MapId=@MapId
  AND p.UserId<>@UserId
  AND p.UpdatedAt>=DATEADD(SECOND,-12,SYSUTCDATETIME())
ORDER BY p.UpdatedAt DESC", cn);
        cmd.Parameters.AddWithValue("@MapId", mapId);
        cmd.Parameters.AddWithValue("@UserId", _currentUser.Id);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new
            {
                userId = r.GetInt32(0),
                name = r.GetString(1),
                email = r.GetString(2),
                x = r.IsDBNull(3) ? (double?)null : Convert.ToDouble(r.GetValue(3)),
                y = r.IsDBNull(4) ? (double?)null : Convert.ToDouble(r.GetValue(4)),
                nodeId = r.IsDBNull(5) ? "" : r.GetString(5),
                action = r.IsDBNull(6) ? "смотрит карту" : r.GetString(6),
                updatedAt = r.GetDateTime(7).ToString("HH:mm:ss")
            });
        }
        return new { ok = true, presence = rows };
    }

    private bool CanReadMap(SqlConnection cn, int mapId, int userId) =>
        ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps m LEFT JOIN MapShares ms ON ms.MapId=m.Id AND ms.UserId=@UserId WHERE m.Id=@MapId AND (m.UserId=@UserId OR ms.UserId=@UserId)", ("@MapId", mapId), ("@UserId", userId)) > 0;

    private bool CanEditMap(SqlConnection cn, int mapId, int userId) =>
        ScalarInt(cn, "SELECT COUNT(*) FROM MindMaps m LEFT JOIN MapShares ms ON ms.MapId=m.Id AND ms.UserId=@UserId AND ms.AccessRole='Editor' WHERE m.Id=@MapId AND (m.UserId=@UserId OR ms.UserId=@UserId)", ("@MapId", mapId), ("@UserId", userId)) > 0;

    private MindMap? ReadMapById(SqlConnection cn, int mapId, int userId)
    {
        using var cmd = new SqlCommand(@"
SELECT m.*, owner.Name AS OwnerName, updater.Name AS UpdatedByName,
       CASE WHEN m.UserId=@UserId THEN 'Owner' ELSE ISNULL(ms.AccessRole,'Viewer') END AS AccessRole
FROM MindMaps m
JOIN Users owner ON owner.Id=m.UserId
LEFT JOIN Users updater ON updater.Id=m.UpdatedByUserId
LEFT JOIN MapShares ms ON ms.MapId=m.Id AND ms.UserId=@UserId
WHERE m.Id=@MapId", cn);
        cmd.Parameters.AddWithValue("@MapId", mapId);
        cmd.Parameters.AddWithValue("@UserId", userId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadMap(r) : null;
    }

    private void AddMapChange(int mapId, string action, int version)
    {
        try
        {
            Exec("INSERT INTO MapChanges(MapId,UserId,Action,Version,CreatedAt) VALUES(@MapId,@UserId,@Action,@Version,SYSUTCDATETIME())",
                ("@MapId", mapId), ("@UserId", _currentUser?.Id), ("@Action", action), ("@Version", version));
        }
        catch { }
    }

    // ── Обеспечение таблиц ──────────────────────────────────

    private void EnsureCollaborationSchema()
    {
        Exec(@"
IF COL_LENGTH('MindMaps','Version') IS NULL ALTER TABLE MindMaps ADD Version INT NOT NULL CONSTRAINT DF_MindMaps_Version DEFAULT 1;
IF COL_LENGTH('MindMaps','UpdatedByUserId') IS NULL ALTER TABLE MindMaps ADD UpdatedByUserId INT NULL;
IF OBJECT_ID('MapShares','U') IS NULL
CREATE TABLE MapShares(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 MapId INT NOT NULL,
 UserId INT NOT NULL,
 AccessRole NVARCHAR(20) NOT NULL CHECK (AccessRole IN ('Editor','Viewer')),
 CreatedByUserId INT NULL,
 CreatedAt DATETIME2 NOT NULL,
 CONSTRAINT UQ_MapShares_Map_User UNIQUE(MapId,UserId),
 CONSTRAINT FK_MapShares_Map FOREIGN KEY(MapId) REFERENCES MindMaps(Id) ON DELETE NO ACTION,
 CONSTRAINT FK_MapShares_User FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE NO ACTION,
 CONSTRAINT FK_MapShares_CreatedByUser FOREIGN KEY(CreatedByUserId) REFERENCES Users(Id) ON DELETE NO ACTION
);
IF OBJECT_ID('MapShares','U') IS NOT NULL
BEGIN
    IF COL_LENGTH('MapShares','CreatedByUserId') IS NULL ALTER TABLE MapShares ADD CreatedByUserId INT NULL;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_Map' AND parent_object_id=OBJECT_ID('MapShares'))
        ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_Map FOREIGN KEY(MapId) REFERENCES MindMaps(Id) ON DELETE NO ACTION;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_User' AND parent_object_id=OBJECT_ID('MapShares'))
        ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_User FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE NO ACTION;
    IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name='FK_MapShares_CreatedByUser' AND parent_object_id=OBJECT_ID('MapShares'))
        ALTER TABLE MapShares ADD CONSTRAINT FK_MapShares_CreatedByUser FOREIGN KEY(CreatedByUserId) REFERENCES Users(Id) ON DELETE NO ACTION;
END;
IF OBJECT_ID('MapChanges','U') IS NULL
CREATE TABLE MapChanges(
 Id INT IDENTITY(1,1) PRIMARY KEY,
 MapId INT NOT NULL,
 UserId INT NULL,
 Action NVARCHAR(40) NOT NULL,
 Version INT NOT NULL,
 CreatedAt DATETIME2 NOT NULL
);
IF OBJECT_ID('MapPresence','U') IS NULL
CREATE TABLE MapPresence(
 MapId INT NOT NULL,
 UserId INT NOT NULL,
 X FLOAT NULL,
 Y FLOAT NULL,
 NodeId NVARCHAR(80) NULL,
 Action NVARCHAR(80) NULL,
 UpdatedAt DATETIME2 NOT NULL,
 CONSTRAINT PK_MapPresence PRIMARY KEY(MapId,UserId),
 CONSTRAINT FK_MapPresence_Map FOREIGN KEY(MapId) REFERENCES MindMaps(Id) ON DELETE NO ACTION,
 CONSTRAINT FK_MapPresence_User FOREIGN KEY(UserId) REFERENCES Users(Id) ON DELETE NO ACTION
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MapPresence_Map_UpdatedAt' AND object_id=OBJECT_ID('MapPresence')) CREATE INDEX IX_MapPresence_Map_UpdatedAt ON MapPresence(MapId,UpdatedAt);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MapShares_UserId' AND object_id=OBJECT_ID('MapShares')) CREATE INDEX IX_MapShares_UserId ON MapShares(UserId);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_MapChanges_MapId' AND object_id=OBJECT_ID('MapChanges')) CREATE INDEX IX_MapChanges_MapId ON MapChanges(MapId,Version);
");
    }

    private void EnsureAiHistoryTable()
    {
        Exec(@"IF OBJECT_ID('AiHistory','U') IS NULL CREATE TABLE AiHistory(Id INT IDENTITY(1,1) PRIMARY KEY,UserId INT NOT NULL,Query NVARCHAR(2000) NOT NULL,Result NVARCHAR(MAX) NOT NULL,CreatedAt DATETIME2 NOT NULL);");
    }
    private void EnsureRemindersTable()
    {
        Exec(@"IF OBJECT_ID('Reminders','U') IS NULL CREATE TABLE Reminders(Id INT IDENTITY(1,1) PRIMARY KEY,UserId INT NOT NULL,Text NVARCHAR(500) NOT NULL,RemindAt DATETIME2 NOT NULL,IsDone BIT NOT NULL DEFAULT 0,CreatedAt DATETIME2 NOT NULL);");
    }
    private void EnsureQuotasTable()
    {
        Exec(@"IF OBJECT_ID('Quotas','U') IS NULL CREATE TABLE Quotas(UserId INT NOT NULL PRIMARY KEY,MapLimit INT NOT NULL DEFAULT 50,NodeLimit INT NOT NULL DEFAULT 500);");
    }

    private int ScalarInt(SqlConnection cn, string sql, params (string Name, object? Value)[] p)
    {
        using var cmd = new SqlCommand(sql, cn);
        foreach (var x in p) cmd.Parameters.AddWithValue(x.Name, x.Value ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }
}
