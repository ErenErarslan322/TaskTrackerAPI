using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using TaskTrackerAPI.Data;

namespace TaskTrackerAPI.Hubs
{
    [Authorize]
    public class AppHub(AppDbContext db) : Hub
    {
        // Hangi kullanıcının hangi durumla bağlı olduğunu canlı tutan sözlük (Username -> Status)
        private static readonly ConcurrentDictionary<string, string> UserStatuses = new();

        //  Kullanıcı giriş yaptığında veya bağlandığında tetiklenir
        public async Task RegisterUser(string username, string status = "Çevrimiçi")
        {
            await ChangeUserStatus(username, status);

            // Herkese bu kullanıcının yeni durumunu ve güncel listeyi yayınla
            await Clients.Caller.SendAsync("ReceiveAllStatuses", UserStatuses);
        }

        //  Kullanıcı Ayarlar'dan durumunu değiştirdiğinde veya çıkış yaptığında tetiklenir
        public async Task ChangeUserStatus(string username, string newStatus)
        {
            var key = GetAccountName(username).ToLowerInvariant();
            if (newStatus is not ("Çevrimiçi" or "Dışarıda" or "Çevrimdışı"))
                throw new HubException("Geçersiz kullanıcı durumu.");

            UserStatuses[key] = newStatus;
            await Clients.All.SendAsync("UserStatusChanged", key, newStatus);
        }

        //  Kullanıcılar arası anlık mesaj gönderme
        public async Task SendPrivateMessage(string sender, string receiver, string message)
        {
            var senderName = GetAccountName(sender);
            var senderId = Context.UserIdentifier!;
            if (string.IsNullOrWhiteSpace(receiver) || string.IsNullOrWhiteSpace(message)) return;

            var receiverName = receiver.Trim();
            var recipients = await db.Users.AsNoTracking()
                .Where(user => user.Username == receiverName)
                .Select(user => new { user.Id, user.Username })
                .Take(2)
                .ToListAsync(Context.ConnectionAborted);
            if (recipients.Count != 1 ||
                !string.Equals(recipients[0].Username, receiverName, StringComparison.OrdinalIgnoreCase))
                throw new HubException("Alıcı bulunamadı.");

            var recipient = recipients[0];
            var recipientId = recipient.Id.ToString(CultureInfo.InvariantCulture);

            var payload = new
            {
                sender = senderName,
                receiver = recipient.Username,
                text = message.Trim(),
                id = Guid.NewGuid(),
                createdAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                timestamp = DateTime.Now.ToString("HH:mm")
            };

            // Mesajı hem alıcıya hem de gönderenin kendi ekranına anında ilet
            var userIds = senderId == recipientId ? new[] { senderId } : [senderId, recipientId];
            await Clients.Users(userIds).SendAsync("ReceiveMessage", payload);
        }

        private string GetAccountName(string requestedName)
        {
            var name = Context.User?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(Context.UserIdentifier) ||
                !string.Equals(name, requestedName?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new HubException("Kullanıcı kimliği oturumla eşleşmiyor.");

            return name;
        }
    }
}
