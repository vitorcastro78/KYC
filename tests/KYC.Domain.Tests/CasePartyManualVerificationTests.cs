using KYC.Domain.Entities;
using KYC.Domain.Enums;

namespace KYC.Domain.Tests;

public class CasePartyManualVerificationTests
{
    private static CaseParty NewParty(string name) =>
        CaseParty.Create(Guid.NewGuid(), EntityType.Company, name, null, EntityRole.Ubo, 10m, 1, null);

    [Fact]
    public void RecordManualVerification_without_reference_generates_collision_free_session_id()
    {
        // O fallback antigo (manual-{timestamp de segundos}) colidia quando duas
        // verificações manuais ocorrem no mesmo segundo (duplo submit ou dois UBOs
        // em rápida sucessão). Como VerificationSessionId não tem unique constraint
        // e a lookup usa FirstOrDefault, uma colisao resolveria a party/caso errado.
        // O identificador sintético tem de ser unico por verificacao.
        var sessionIds = new HashSet<string>();
        for (var i = 0; i < 500; i++)
        {
            var party = NewParty($"Empresa {i}");
            party.RecordManualVerification("verificacao manual de contingencia", null);
            sessionIds.Add(party.VerificationSessionId!);
        }

        Assert.Equal(500, sessionIds.Count);
    }

    [Fact]
    public void RecordManualVerification_with_reference_uses_trimmed_reference()
    {
        var party = NewParty("Empresa");
        party.RecordManualVerification("justificacao", "  DOC-123  ");

        Assert.Equal("DOC-123", party.VerificationSessionId);
        Assert.Equal(IdentityVerificationStatus.Verified, party.VerificationStatus);
        Assert.Equal(IdentityVerificationMethod.ThirdPartyReliance, party.VerificationMethod);
    }
}