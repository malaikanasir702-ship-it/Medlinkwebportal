using System.Collections.Generic;
using System.Threading.Tasks;
using MedLinkPortal.Models;

namespace MedLinkPortal.Services
{
    public interface IAiChatService
    {
        Task<AiChatResponse> ProcessMessageAsync(string userId, string message);
        Task<List<AiChatMessage>> GetChatHistoryAsync(string userId);
        Task ClearHistoryAsync(string userId);

        // Health Analysis AI
        Task<AIHealthReport> GenerateHealthAnalysisAsync(HealthAnalysisInput input, string patientName);
        Task<SleepData> GenerateSleepAnalysisAsync(HealthAnalysisInput input, string patientName);

        // Enterprise AI Layer
        Task<string> ExtractClinicalDataAsync(string fileUrl, string docType);
        Task<string> ClassifyMedicalDataAsync(string extractedJson);
        Task<string> ExtractRelationshipsAsync(string anonymizedCaseJson);
        Task<string> GenerateMatchReasoningAsync(string doctorName, string doctorSpecialty, string patientSymptoms, string urgency);

        // AI Diagnostic Lab
        Task<DiagnosticLabResult> AnalyzeDiagnosticFileAsync(string fileName, string contentType, byte[] fileBytes);

        // Live Consultation Transcription Translation
        Task<(string English, string Urdu, string DetectedLanguage)> TranslateMedicalSpeechAsync(string text);

        // Full-Call Audio Transcription (Groq Whisper)
        Task<(string Transcript, string English, string Urdu, string DetectedLanguage)> TranscribeAndTranslateAudioAsync(byte[] audioBytes, string fileName);
    }

    public class AiChatResponse
    {
        public string Reply { get; set; }
        public bool IsComplete { get; set; }
        public List<Doctor> SuggestedDoctors { get; set; } = new List<Doctor>();
    }

    public class DiagnosticLabResult
    {
        public string Summary { get; set; } = string.Empty;
        public string RiskStatus { get; set; } = "Action Needed"; // Normal | Action Needed | Critical
        public string RecommendedSpecialty { get; set; } = "General Physician";
        public string NextSteps { get; set; } = string.Empty;
        public List<Doctor> SuggestedDoctors { get; set; } = new List<Doctor>();
    }
}
