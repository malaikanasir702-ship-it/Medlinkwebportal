using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace MedLinkPortal.Migrations
{
    /// <inheritdoc />
    public partial class AddTriageSystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "WantsHotel",
                table: "MedicalTourismRequests",
                type: "boolean",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<bool>(
                name: "WantsAirportPickup",
                table: "MedicalTourismRequests",
                type: "boolean",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<string>(
                name: "TransportPreference",
                table: "MedicalTourismRequests",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true,
                oldDefaultValue: "Not Required");

            migrationBuilder.AlterColumn<string>(
                name: "HotelPreference",
                table: "MedicalTourismRequests",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true,
                oldDefaultValue: "Not Required");

            migrationBuilder.CreateTable(
                name: "TriageRequests",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SessionId = table.Column<string>(type: "text", nullable: false),
                    PatientUserId = table.Column<string>(type: "text", nullable: false),
                    Symptoms = table.Column<string>(type: "text", nullable: false),
                    Duration = table.Column<string>(type: "text", nullable: false),
                    Intensity = table.Column<int>(type: "integer", nullable: false),
                    Priority = table.Column<string>(type: "text", nullable: false),
                    Specialty = table.Column<string>(type: "text", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AssignedDoctorId = table.Column<int>(type: "integer", nullable: true),
                    AssignedDoctorUserId = table.Column<string>(type: "text", nullable: true),
                    AssignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DoctorResponseDeadline = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TriedDoctorIds = table.Column<string>(type: "text", nullable: false),
                    EscalationCount = table.Column<int>(type: "integer", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevenueAmount = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TriageRequests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TriageRequests_AspNetUsers_PatientUserId",
                        column: x => x.PatientUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VisaApplications",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReferenceId = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    UserId = table.Column<string>(type: "text", nullable: false),
                    TourismRequestId = table.Column<int>(type: "integer", nullable: true),
                    FullName = table.Column<string>(type: "text", nullable: false),
                    Nationality = table.Column<string>(type: "text", nullable: false),
                    PassportNumber = table.Column<string>(type: "text", nullable: false),
                    PassportExpiry = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    TreatmentType = table.Column<string>(type: "text", nullable: false),
                    HospitalName = table.Column<string>(type: "text", nullable: true),
                    PlannedArrivalDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    MedicalReportsUrl = table.Column<string>(type: "text", nullable: true),
                    BankStatementUrl = table.Column<string>(type: "text", nullable: true),
                    PassportCopyUrl = table.Column<string>(type: "text", nullable: true),
                    AdditionalNotes = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    AdminNotes = table.Column<string>(type: "text", nullable: true),
                    InvitationLetterUrl = table.Column<string>(type: "text", nullable: true),
                    ProcessedBy = table.Column<string>(type: "text", nullable: true),
                    ProcessedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisaApplications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisaApplications_MedicalTourismRequests_TourismRequestId",
                        column: x => x.TourismRequestId,
                        principalTable: "MedicalTourismRequests",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "TriageSessions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TriageRequestId = table.Column<int>(type: "integer", nullable: false),
                    DoctorUserId = table.Column<string>(type: "text", nullable: false),
                    PatientUserId = table.Column<string>(type: "text", nullable: false),
                    StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                    TotalRevenue = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    DoctorShare = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    PlatformShare = table.Column<decimal>(type: "numeric(18,2)", nullable: false),
                    DoctorPaid = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TriageSessions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TriageSessions_TriageRequests_TriageRequestId",
                        column: x => x.TriageRequestId,
                        principalTable: "TriageRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MedicalTourismRequests_PreArrivalAppointmentId",
                table: "MedicalTourismRequests",
                column: "PreArrivalAppointmentId");

            migrationBuilder.CreateIndex(
                name: "IX_TriageRequests_AssignedDoctorId",
                table: "TriageRequests",
                column: "AssignedDoctorId");

            migrationBuilder.CreateIndex(
                name: "IX_TriageRequests_PatientUserId",
                table: "TriageRequests",
                column: "PatientUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TriageRequests_SessionId",
                table: "TriageRequests",
                column: "SessionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TriageRequests_Status",
                table: "TriageRequests",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_TriageSessions_DoctorUserId",
                table: "TriageSessions",
                column: "DoctorUserId");

            migrationBuilder.CreateIndex(
                name: "IX_TriageSessions_TriageRequestId",
                table: "TriageSessions",
                column: "TriageRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VisaApplications_TourismRequestId",
                table: "VisaApplications",
                column: "TourismRequestId");

            migrationBuilder.AddForeignKey(
                name: "FK_MedicalTourismRequests_Appointments_PreArrivalAppointmentId",
                table: "MedicalTourismRequests",
                column: "PreArrivalAppointmentId",
                principalTable: "Appointments",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MedicalTourismRequests_Appointments_PreArrivalAppointmentId",
                table: "MedicalTourismRequests");

            migrationBuilder.DropTable(
                name: "TriageSessions");

            migrationBuilder.DropTable(
                name: "VisaApplications");

            migrationBuilder.DropTable(
                name: "TriageRequests");

            migrationBuilder.DropIndex(
                name: "IX_MedicalTourismRequests_PreArrivalAppointmentId",
                table: "MedicalTourismRequests");

            migrationBuilder.AlterColumn<bool>(
                name: "WantsHotel",
                table: "MedicalTourismRequests",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AlterColumn<bool>(
                name: "WantsAirportPickup",
                table: "MedicalTourismRequests",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean");

            migrationBuilder.AlterColumn<string>(
                name: "TransportPreference",
                table: "MedicalTourismRequests",
                type: "text",
                nullable: true,
                defaultValue: "Not Required",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "HotelPreference",
                table: "MedicalTourismRequests",
                type: "text",
                nullable: true,
                defaultValue: "Not Required",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
