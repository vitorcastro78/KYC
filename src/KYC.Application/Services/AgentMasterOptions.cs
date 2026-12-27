namespace KYC.Application.Services;

/// <summary>Opções do agente master. O fallback determinístico é opcional (<see cref="FallbackEnabled"/>).</summary>
public sealed class AgentMasterOptions
{
    /// <summary>Quando false, um outcome com fallback é tratado como falha explícita (não conclui com sucesso).</summary>
    public bool FallbackEnabled { get; set; } = true;
}