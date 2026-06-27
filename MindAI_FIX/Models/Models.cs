namespace MindAI.Models;

public enum UserRole { User, Admin }
public enum UserStatus { Active, Blocked }

public class User
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.User;
    public UserStatus Status { get; set; } = UserStatus.Active;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? LastLoginAt { get; set; }
}

public class MindMap
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public string Title { get; set; } = "Новая mind-карта";
    public string Description { get; set; } = "";
    public List<MindNode> Nodes { get; set; } = new();
    public List<MindEdge> Edges { get; set; } = new();
    public bool IsFavourite { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    // Поля для совместной работы. Owner/AccessRole приходят из БД и нужны интерфейсу.
    public string OwnerName { get; set; } = "";
    public string AccessRole { get; set; } = "Owner"; // Owner / Editor / Viewer
    public int Version { get; set; } = 1;
    public int? UpdatedByUserId { get; set; }
    public string UpdatedByName { get; set; } = "";
}

public class MindNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Label { get; set; } = "Узел";
    public string Notes { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public string Color { get; set; } = "#7C3AED";
    public string Shape { get; set; } = "rounded";
    public bool IsRoot { get; set; }
    public string? ParentId { get; set; }
}

public class MindEdge
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string SourceId { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string Color { get; set; } = "#94A3B8";
    public string Label { get; set; } = "";
}

public class ImportedAiFile
{
    public string FileName { get; set; } = "Файл";
    public string MimeType { get; set; } = "text/plain";
    public string Text { get; set; } = "";
    public string Base64 { get; set; } = "";
    public bool IsBinary => !string.IsNullOrWhiteSpace(Base64);
}
