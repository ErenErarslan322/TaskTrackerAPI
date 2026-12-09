namespace TaskTrackerAPI.Models;

public class SubTask
{
    public int Id { get; set; }
    public string TaskId { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore]
    public TaskItem Task { get; set; } = null!;
    public string Title { get; set; } = string.Empty;
    public bool IsCompleted { get; set; }
}