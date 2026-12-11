using Fixedfy.Application.Identity;
using Fixedfy.Application.Identity.Commands;
using Fixedfy.Application.Identity.Ports;
using Fixedfy.Application.Identity.Tests.Support;
using Fixedfy.Domain.Common;
using Fixedfy.Domain.Identity;
using Fixedfy.Domain.Identity.ValueObjects;
using FluentAssertions;
using MediatR;
using NSubstitute;
using Xunit;

namespace Fixedfy.Application.Identity.Tests;

/// <summary>Casos de uso US-5/H11 (spec 003): gestión de usuarios por el Admin.</summary>
public class ManageUserCommandTests
{
    private readonly InMemoryOrganizationRepository _organizations = new();
    private readonly InMemoryRefreshTokenStore _refreshTokens = new();
    private readonly FakeMembershipPermissionsResolver _permissions = new(granted: true);
    private readonly RecordingAuditLogger _audit = new();

    private readonly Organization _organization;
    private readonly User _admin;

    public ManageUserCommandTests()
    {
        (_organization, _admin) = TestTenancy.CreateOrganization();
        _organizations.AddAsync(_organization).GetAwaiter().GetResult();
    }

    private ManageUserCommandHandler CreateHandler() =>
        new(_organizations, _permissions, _refreshTokens, TestTenancy.Clock, Substitute.For<IPublisher>());

    private ManageUserCommand Command(
        Guid targetUserId,
        string? status = null,
        string? role = null) =>
        new(_organization.Id.Value, _admin.Id.Value, targetUserId, status, role, "10.0.0.1");

    [Fact]
    public async Task Manage_ActivateInvitedMember_MembershipBecomesActive()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", status: MembershipStatus.Invited, passwordChangeRequired: true);

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, status: "active"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Active");
        result.Value.PreviousStatus.Should().Be("Invited");
        // La reactivación conserva PasswordChangeRequired (solo lo limpia el primer cambio).
        result.Value.PasswordChangeRequired.Should().BeTrue();
        TestTenancy.GetMember(_organization, membership.UserId.Value).Status.Value.Should().Be("Active");
    }

    [Fact]
    public async Task Manage_DeactivateActiveMember_MembershipBecomesDeactivated()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test");

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, status: "deactivated"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Deactivated");
        TestTenancy.GetMember(_organization, membership.UserId.Value).Status.Value.Should().Be("Deactivated");
    }

    [Fact]
    public async Task Manage_ChangeRole_RoleIsUpdated()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", role: "Agent");

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, role: "Reporter"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Role.Should().Be("Reporter");
        result.Value.PreviousRole.Should().Be("Agent");
    }

    /// <summary>H11: status+role en una ÚNICA mutación atómica sobre la combinación resultante.</summary>
    [Fact]
    public async Task Manage_CombinedStatusAndRole_AppliedAtomicallyInOneSave()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", status: MembershipStatus.Invited);

        var result = await CreateHandler().Handle(
            Command(membership.UserId.Value, status: "active", role: "Agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Active");
        result.Value.Role.Should().Be("Agent");
        result.Value.PreviousStatus.Should().Be("Invited");
        // El campo rol fue enviado (no-op idempotente): se informa el valor previo igual al nuevo.
        result.Value.PreviousRole.Should().Be("Agent");
        result.Value.Role.Should().Be("Agent");
        _organizations.SaveChangesCalls.Should().Be(1);
    }

    /// <summary>H11: el invariante se evalúa sobre la COMBINACIÓN resultante: desactivar al
    /// último admin ACTIVO falla, pero cambiarle el rol conservando Active también es admin.</summary>
    [Fact]
    public async Task Manage_CombinedDemotionKeepsOtherAdmin_Succeeds()
    {
        // Org con DOS admins activos: degradar uno no rompe el invariante.
        var secondAdmin = TestTenancy.AddMember(_organization, "second@acme.test", role: "TenantAdmin");

        var result = await CreateHandler().Handle(Command(secondAdmin.UserId.Value, role: "Agent"), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Role.Should().Be("Agent");
        result.Value.Status.Should().Be("Active");
    }

    /// <summary>Validador H11: el cuerpo exige al menos un campo (⇒ 400 en Api).</summary>
    [Fact]
    public void Validator_NoFieldsProvided_IsInvalid()
    {
        var validator = new ManageUserCommandValidator();
        var result = validator.Validate(Command(Guid.NewGuid()));

        result.IsValid.Should().BeFalse();
    }

    [Fact]
    public void Validator_UnknownStatus_IsInvalid()
    {
        var validator = new ManageUserCommandValidator();
        var result = validator.Validate(Command(Guid.NewGuid(), status: "paused"));

        result.IsValid.Should().BeFalse();
    }

    /// <summary>Transversal §2: autogestión bloqueada (409).</summary>
    [Fact]
    public async Task Manage_TargetIsActor_ReturnsSelfManagement()
    {
        var result = await CreateHandler().Handle(Command(_admin.Id.Value, status: "deactivated"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.SelfManagement.Code);
    }

    /// <summary>US-7: target de otra organización ⇒ 404 (no revela existencia).</summary>
    [Fact]
    public async Task Manage_TargetOfOtherOrganization_ReturnsUserNotFound()
    {
        var (otherOrg, otherAdmin) = TestTenancy.CreateOrganization("other");

        var result = await CreateHandler().Handle(Command(otherAdmin.Id.Value, status: "deactivated"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(TenancyErrors.UserNotFound.Code);
        result.Error.Code.Should().NotBe(TenancyErrors.Forbidden.Code);
    }

    [Fact]
    public async Task Manage_UnknownTarget_ReturnsUserNotFound()
    {
        var result = await CreateHandler().Handle(Command(Guid.NewGuid(), status: "active"), default);

        result.Error.Code.Should().Be(TenancyErrors.UserNotFound.Code);
    }

    /// <summary>US-4/AGENTS §13: sin User:Manage ⇒ 403 Forbidden, sin tocar el agregado.</summary>
    [Fact]
    public async Task Manage_ActorWithoutPermission_ReturnsForbidden()
    {
        var permissions = new FakeMembershipPermissionsResolver(granted: false);
        var handler = new ManageUserCommandHandler(_organizations, permissions, _refreshTokens, TestTenancy.Clock, Substitute.For<IPublisher>());
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test");

        var result = await handler.Handle(Command(membership.UserId.Value, status: "deactivated"), default);

        result.Error.Code.Should().Be(TenancyErrors.Forbidden.Code);
        permissions.Queries.Should().ContainSingle().Which.Permission.Should().Be(Authorization.Permissions.UserManage);
        TestTenancy.GetMember(_organization, membership.UserId.Value).Status.Value.Should().Be("Active");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>Último admin: dejar la org sin TenantAdmin activo ⇒ error de dominio (422 en Api).
    /// El permiso del actor lo resuelve la BD por petición; el invariante lo aplica la raíz.</summary>
    [Fact]
    public async Task Manage_DemoteLastActiveAdmin_ReturnsLastActiveAdminError()
    {
        // La única membership admin activa es la del fundador; el actor (con User:Manage
        // concedido por el resolver) intenta desactivarla.
        var founderMembership = TestTenancy.GetMember(_organization, _admin.Id.Value);
        var actorId = Guid.NewGuid(); // actor no-miembro: el fake concede el permiso

        var result = await CreateHandler().Handle(
            new ManageUserCommand(_organization.Id.Value, actorId, founderMembership.UserId.Value, Status: "deactivated"),
            default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        // Sin estado parcial: el fundador sigue activo y sin guardado.
        founderMembership.Status.Value.Should().Be("Active");
        _organizations.SaveChangesCalls.Should().Be(0);
    }

    /// <summary>H11: la COMBINACIÓN resultante manda — degradar y desactivar al último admin a
    /// la vez falla aunque cada campo "por separado" parezca admisible.</summary>
    [Fact]
    public async Task Manage_CombinedDemotionLeavesNoActiveAdmin_RejectedAtomically()
    {
        var founderMembership = TestTenancy.GetMember(_organization, _admin.Id.Value);
        var actorId = Guid.NewGuid();

        var result = await CreateHandler().Handle(
            new ManageUserCommand(_organization.Id.Value, actorId, founderMembership.UserId.Value,
                Status: "deactivated", Role: "Agent"),
            default);

        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        // Sin estado parcial por la combinación: ni rol ni estado cambiaron.
        founderMembership.Status.Value.Should().Be("Active");
        founderMembership.Role.Value.Should().Be("TenantAdmin");
    }

    /// <summary>Transiciones §6: cambiar el rol de una membership Deactivated es inválido (409).</summary>
    [Fact]
    public async Task Manage_ChangeRoleOfDeactivatedMember_ReturnsInvalidTransition()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test");
        membership.Id.Should().NotBeNull();
        await CreateHandler().Handle(Command(membership.UserId.Value, status: "deactivated"), default);

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, role: "Reporter"), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Membership.InvalidTransition");
    }

    /// <summary>H7/US-8: una entrada de auditoría con la combinación (rol y estado previo→nuevo).</summary>
    [Fact]
    public async Task Manage_CombinedChange_WritesSingleAuditEntryWithCombination()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", role: "Agent", status: MembershipStatus.Invited);
        var behavior = new Behaviors.AuditingBehavior<ManageUserCommand, Result<ManagedUser>>(
            _audit, Substitute.For<IUserRepository>(), new FakeMembershipResolver(null), TestTenancy.Clock);

        var response = await CreateHandler().Handle(
            Command(membership.UserId.Value, status: "active", role: "Reporter"), default);
        await behavior.Handle(
            Command(membership.UserId.Value, status: "active", role: "Reporter"),
            () => Task.FromResult(response),
            default);

        var entry = _audit.Entries.Should().ContainSingle().Subject;
        entry.Action.Should().Be("MemberActivated"); // la transición de estado domina
        entry.Entity.Should().Be("Membership");
        entry.TenantId.Should().Be(_organization.Id.Value);
        entry.ActorId.Should().Be(_admin.Id.Value);
        entry.Diff.Should().Contain("10.0.0.1");
        entry.Diff.Should().Contain("Agent").And.Contain("Reporter");   // rol previo→nuevo
        entry.Diff.Should().Contain("Invited").And.Contain("Active");   // estado previo→nuevo
        // H14: sin email del target ni contraseñas.
        entry.Diff.Should().NotContain("leo@acme.test");
    }

    // ---------- BK-03 (AUD-01): desactivación revoca los refresh tokens del target ----------

    /// <summary>BK-03 (AUD-01): la transición efectiva a Deactivated REVOCa los refresh tokens
    /// del target con motivo <c>MemberDeactivated</c>. En producción la mutación viaja en el
    /// MISMO commit que el cambio de membership (contexto compartido, H3); la prueba end-to-end
    /// de ese commit único está en Api (desactivar→reactivar→refresh sigue denegado).</summary>
    [Fact]
    public async Task Manage_DeactivateActiveMember_RevokesTargetRefreshTokensAsMemberDeactivated()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test");
        var token = CreateRefreshTokenFor(membership.UserId);
        await _refreshTokens.AddAsync(token);

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, status: "deactivated"), default);

        result.IsSuccess.Should().BeTrue();
        token.IsRevoked.Should().BeTrue();
        token.RevokedReason.Should().Be("MemberDeactivated");
    }

    /// <summary>BK-03 — el resto de transiciones NO cambia: un cambio SOLO de rol conserva las
    /// sesiones del miembro (revocarlo sería cerrarle sesión sin motivo).</summary>
    [Fact]
    public async Task Manage_ChangeRoleOnly_DoesNotRevokeRefreshTokens()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", role: "Agent");
        var token = CreateRefreshTokenFor(membership.UserId);
        await _refreshTokens.AddAsync(token);

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, role: "Reporter"), default);

        result.IsSuccess.Should().BeTrue();
        token.IsRevoked.Should().BeFalse();
    }

    /// <summary>BK-03 — la reactivación (Invited→Active) tampoco revoca: los tokens ya fueron
    /// revocados por la desactivación previa y aquí no hay cadena viva que matar.</summary>
    [Fact]
    public async Task Manage_ActivateInvitedMember_DoesNotRevokeRefreshTokens()
    {
        var membership = TestTenancy.AddMember(_organization, "leo@acme.test", status: MembershipStatus.Invited);
        var token = CreateRefreshTokenFor(membership.UserId);
        await _refreshTokens.AddAsync(token);

        var result = await CreateHandler().Handle(Command(membership.UserId.Value, status: "active"), default);

        result.IsSuccess.Should().BeTrue();
        token.IsRevoked.Should().BeFalse();
    }

    /// <summary>BK-03 — un fallo de dominio (último admin) NO deja revocaciones: la operación
    /// falla antes de tocar tokens (sin éxito parcial).</summary>
    [Fact]
    public async Task Manage_LastActiveAdminRejection_DoesNotRevokeTargetRefreshTokens()
    {
        var founderMembership = TestTenancy.GetMember(_organization, _admin.Id.Value);
        var token = CreateRefreshTokenFor(founderMembership.UserId);
        await _refreshTokens.AddAsync(token);
        var actorId = Guid.NewGuid(); // actor no-miembro: el fake concede el permiso

        var result = await CreateHandler().Handle(
            new ManageUserCommand(_organization.Id.Value, actorId, founderMembership.UserId.Value, Status: "deactivated"),
            default);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Organization.LastActiveAdmin");
        token.IsRevoked.Should().BeFalse();
    }

    private static RefreshToken CreateRefreshTokenFor(UserId userId) => RefreshToken.Create(
        userId,
        Guid.NewGuid(), // tenant del token: dato del token, no de identidad (D4/ola 2)
        new string('a', 64),
        previousTokenHash: null,
        expiresAt: TestTenancy.Clock.UtcNow.AddDays(7),
        TestTenancy.Clock);
}
