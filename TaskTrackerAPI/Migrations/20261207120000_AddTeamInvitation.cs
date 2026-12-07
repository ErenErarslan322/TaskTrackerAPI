using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TaskTrackerAPI.Data;

namespace TaskTrackerAPI.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261207120000_AddTeamInvitation")]
public class AddTeamInvitation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "TeamId",
            table: "Notifications",
            type: "uniqueidentifier",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "TeamId", table: "Notifications");
    }
}
