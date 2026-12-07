using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TaskTrackerAPI.Data;

namespace TaskTrackerAPI.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207130000_AddTaskCompletionTime")]
public class AddTaskCompletionTime : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "CompletedAtUtc",
            table: "Tasks",
            type: "datetime2",
            nullable: true);

        migrationBuilder.Sql("UPDATE [Tasks] SET [CompletedAtUtc] = SYSUTCDATETIME() WHERE [IsCompleted] = 1;");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CompletedAtUtc", table: "Tasks");
    }
}
