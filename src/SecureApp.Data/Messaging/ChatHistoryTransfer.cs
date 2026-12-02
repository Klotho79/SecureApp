using System.Text.Json;
using SecureApp.Data.Cryptography;
using SecureApp.Data.Persistence;
using SecureApp.Domain.Common;
using SecureApp.Domain.Entities;
using SecureApp.Domain.Enums;
using SecureApp.Domain.Interfaces.Repositories;
using SecureApp.Domain.Interfaces.Services;
using SecureApp.Domain.ValueObjects;

namespace SecureApp.Data.Messaging;

/// <inheritdoc cref="IChatHistoryTransfer"/>
public sealed class ChatHistoryTransfer : IChatHistoryTransfer
{
    private const int FormatVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ICryptoService _crypto;
    private readonly IChatSessionRepository _sessions;
    private readonly IMessageRepository _messages;
    private readonly IGroupChatRepository _groups;
    private readonly IGroupMemberRepository _groupMembers;
    private readonly IEncryptionKeyMetadataRepository _keyMetadata;
    private readonly IAuditLogger _auditLogger;

    public ChatHistoryTransfer(
        ICryptoService crypto,
        IChatSessionRepository sessions,
        IMessageRepository messages,
        IGroupChatRepository groups,
        IGroupMemberRepository groupMembers,
        IEncryptionKeyMetadataRepository keyMetadata,
        IAuditLogger auditLogger)
    {
        _crypto = crypto ?? throw new ArgumentNullException(nameof(crypto));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _messages = messages ?? throw new ArgumentNullException(nameof(messages));
        _groups = groups ?? throw new ArgumentNullException(nameof(groups));
        _groupMembers = groupMembers ?? throw new ArgumentNullException(nameof(groupMembers));
        _keyMetadata = keyMetadata ?? throw new ArgumentNullException(nameof(keyMetadata));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
    }

    public async Task<ChatHistoryExport> ExportAsync(CancellationToken ct = default)
    {
        var sessionDtos = new List<SessionDto>();
        var messageDtos = new List<MessageDto>();

        foreach (var session in await _sessions.GetAllAsync(ct))
        {
            sessionDtos.Add(new SessionDto(session.Id, session.PeerDisplayName, session.PeerIdentityPublicKey, session.PeerRelayDeviceId,
                session.State, session.CreatedAtUtc, session.LastRatchetedAtUtc));

            foreach (var message in await _messages.GetBySessionAsync(session.Id, null, ct))
            {
                if (message.IsSystemPayload) continue;
                byte[] text;
                try
                {
                    text = await _crypto.DecryptAsync(message.Payload, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    continue; // a row that no longer decrypts (key rotated away) is simply not part of the backup
                }

                messageDtos.Add(new MessageDto(message.Id, message.ChatSessionId, message.Direction, message.Status, text,
                    // The local document id means nothing on another device; the shared-library id still does.
                    message.AttachmentLibraryFileId, message.AttachmentFileName, message.GroupChatId, message.GroupMessageId,
                    message.OriginMessageId, message.SenderRole, message.CreatedAtUtc, message.DeliveredAtUtc, message.ReadAtUtc));
            }
        }

        var groupDtos = new List<GroupDto>();
        foreach (var group in await _groups.GetAllAsync(ct))
        {
            var members = (await _groupMembers.GetByGroupAsync(group.Id, ct))
                .Select(m => new GroupMemberDto(m.DisplayName, m.PublicKey, m.RelayDeviceId, m.CanInvite))
                .ToList();
            groupDtos.Add(new GroupDto(group.Id, group.Name, group.FounderPublicKey, group.CreatedAtUtc, members));
        }

        var payload = new HistoryPayload(FormatVersion, DateTimeOffset.UtcNow, sessionDtos, groupDtos, messageDtos);
        return new ChatHistoryExport(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions), messageDtos.Count);
    }

    public async Task<int> ImportAsync(byte[] json, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Deserialize<HistoryPayload>(json, JsonOptions)
            ?? throw new InvalidOperationException("Záloha historie chatů je prázdná nebo poškozená.");
        if (payload.Version > FormatVersion)
            throw new InvalidOperationException("Záloha historie je z novější verze aplikace — aktualizujte aplikaci.");

        var localIdentityKeyId = await ActiveKeyHelper.GetOrCreateAsync(_keyMetadata, _crypto, _auditLogger, KeyPurpose.ChatIdentity, ct);
        var storageKeyId = await ActiveKeyHelper.GetOrCreateAsync(_keyMetadata, _crypto, _auditLogger, KeyPurpose.MessageStorage, ct);

        // Groups first (header + members), only the ones this device does not know yet.
        var knownGroups = (await _groups.GetAllAsync(ct)).Select(g => g.Id).ToHashSet();
        foreach (var dto in payload.Groups.Where(g => !knownGroups.Contains(g.Id)))
        {
            var group = new GroupChat(dto.Id, dto.Name, dto.FounderPublicKey);
            EntityMaterializer.Set(group, nameof(Entity.CreatedAtUtc), dto.CreatedAtUtc);
            await _groups.UpsertAsync(group, ct);
            var members = dto.Members.Select(m => new GroupMember(dto.Id, m.DisplayName, m.PublicKey, m.RelayDeviceId, m.CanInvite)).ToList();
            if (members.Count > 0)
                await _groupMembers.ReplaceAllAsync(dto.Id, members, ct);
        }

        // Sessions: one that already exists is reused; otherwise a live session with the same peer takes the history, and
        // only when there is none the old session comes back Closed (history only — it has no ratchet state).
        var existing = (await _sessions.GetAllAsync(ct)).ToList();
        var targetSession = new Dictionary<Guid, Guid>();
        foreach (var dto in payload.Sessions)
        {
            if (existing.Any(s => s.Id == dto.Id))
            {
                targetSession[dto.Id] = dto.Id;
                continue;
            }

            var live = existing.FirstOrDefault(s => s.State != ChatSessionState.Closed && s.PeerIdentityPublicKey.AsSpan().SequenceEqual(dto.PeerPublicKey));
            if (live is not null)
            {
                targetSession[dto.Id] = live.Id;
                continue;
            }

            var session = new ChatSession(dto.PeerDisplayName, dto.PeerPublicKey, localIdentityKeyId);
            EntityMaterializer.Set(session, nameof(Entity.Id), dto.Id);
            EntityMaterializer.Set(session, nameof(Entity.CreatedAtUtc), dto.CreatedAtUtc);
            EntityMaterializer.Set(session, nameof(ChatSession.State), ChatSessionState.Closed);
            EntityMaterializer.Set(session, nameof(ChatSession.LastRatchetedAtUtc), dto.LastActivityUtc);
            if (dto.PeerRelayDeviceId is { } relayId && relayId != Guid.Empty)
                EntityMaterializer.Set(session, nameof(ChatSession.PeerRelayDeviceId), relayId);
            await _sessions.AddAsync(session, ct);
            existing.Add(session);
            targetSession[dto.Id] = session.Id;
        }

        var added = 0;
        foreach (var dto in payload.Messages.OrderBy(m => m.CreatedAtUtc))
        {
            ct.ThrowIfCancellationRequested();
            if (!targetSession.TryGetValue(dto.SessionId, out var sessionId)) continue;
            if (await _messages.GetByIdAsync(dto.Id, ct) is not null) continue;
            if (dto.Direction == MessageDirection.Inbound && dto.OriginMessageId is { } origin
                && await _messages.FindInboundByOriginAsync(origin, ct) is not null)
                continue;

            var stored = await _crypto.EncryptAsync(dto.Text, storageKeyId, ct);
            // The wire header of the original is gone for good; a unique stand-in (the message id as the "DH key") can never
            // collide with the duplicate check for a real incoming message.
            var header = new RatchetMessageHeader(dto.Id.ToByteArray(), 0, 0);
            var message = new Message(sessionId, dto.Direction, header, stored, null, dto.AttachmentLibraryFileId, dto.AttachmentFileName,
                dto.GroupChatId, dto.GroupMessageId, false, dto.OriginMessageId, dto.SenderRole);
            EntityMaterializer.Set(message, nameof(Entity.Id), dto.Id);
            EntityMaterializer.Set(message, nameof(Entity.CreatedAtUtc), dto.CreatedAtUtc);
            EntityMaterializer.Set(message, nameof(Message.Status), dto.Status);
            EntityMaterializer.Set(message, nameof(Message.DeliveredAtUtc), dto.DeliveredAtUtc);
            EntityMaterializer.Set(message, nameof(Message.ReadAtUtc), dto.ReadAtUtc);
            await _messages.AddAsync(message, ct);
            added++;
        }

        return added;
    }

    private sealed record HistoryPayload(int Version, DateTimeOffset CreatedAtUtc, List<SessionDto> Sessions, List<GroupDto> Groups, List<MessageDto> Messages);

    private sealed record SessionDto(Guid Id, string PeerDisplayName, byte[] PeerPublicKey, Guid? PeerRelayDeviceId, ChatSessionState State,
        DateTimeOffset CreatedAtUtc, DateTimeOffset? LastActivityUtc);

    private sealed record GroupDto(Guid Id, string Name, byte[] FounderPublicKey, DateTimeOffset CreatedAtUtc, List<GroupMemberDto> Members);

    private sealed record GroupMemberDto(string DisplayName, byte[] PublicKey, Guid RelayDeviceId, bool CanInvite);

    private sealed record MessageDto(Guid Id, Guid SessionId, MessageDirection Direction, MessageStatus Status, byte[] Text,
        Guid? AttachmentLibraryFileId, string? AttachmentFileName, Guid? GroupChatId, Guid? GroupMessageId, Guid? OriginMessageId,
        Role? SenderRole, DateTimeOffset CreatedAtUtc, DateTimeOffset? DeliveredAtUtc, DateTimeOffset? ReadAtUtc);
}
