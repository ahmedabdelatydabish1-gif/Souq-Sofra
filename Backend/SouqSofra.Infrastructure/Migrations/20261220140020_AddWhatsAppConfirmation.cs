using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SouqSofra.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddWhatsAppConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "WhatsAppConfirmedAt",
                table: "Orders",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WhatsAppConfirmedAt",
                table: "Orders");
        }
    }
}
