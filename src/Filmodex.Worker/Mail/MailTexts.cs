using Filmodex.Data;

namespace Filmodex.Worker.Mail;

/// <summary>Treści wiadomości po polsku i angielsku. Zwykły tekst, bez HTML.</summary>
public static class MailTexts
{
    public static (string Subject, string Body) For(string kind, MailPayload payload)
    {
        var (name, link) = (payload.AppName, payload.Link);
        var polish = payload.Language != "en";
        var (subject, text) = (kind, polish) switch
        {
            ("invitation", true) => ($"Zaproszenie do {name}", $"Masz zaproszenie do portalu {name}. Otwórz link, aby założyć konto. Działa raz, przez 7 dni."),
            ("invitation", _) => ($"Invitation to {name}", $"You have been invited to {name}. Open the link to create your account. It works once, for 7 days."),
            ("registration", true) => ($"Dokończ zakładanie konta w {name}", "Otwórz link, aby założyć konto. Działa raz, przez 24 godziny."),
            ("registration", _) => ($"Finish creating your {name} account", "Open the link to create your account. It works once, for 24 hours."),
            ("account_exists", true) => ($"Masz już konto w {name}", "Ktoś próbował założyć konto na ten adres, ale ono już istnieje. Jeśli nie pamiętasz hasła, wybierz na stronie logowania „Nie pamiętam hasła”."),
            ("account_exists", _) => ($"You already have a {name} account", "Someone tried to create an account with this address, but it already exists. If you forgot your password, choose \"I forgot my password\" on the sign-in page."),
            ("reset", true) => ($"Nowe hasło do {name}", "Otwórz link, aby ustawić nowe hasło. Działa raz. Jeśli to nie Twoja prośba, zignoruj tę wiadomość, a hasło się nie zmieni."),
            ("reset", _) => ($"New password for {name}", "Open the link to set a new password. It works once. If you did not ask for this, ignore this message and your password will not change."),
            ("verification", true) => ($"Potwierdź adres e-mail w {name}", "Otwórz link, aby potwierdzić ten adres. Działa raz, przez 24 godziny."),
            ("verification", _) => ($"Confirm your e-mail address in {name}", "Open the link to confirm this address. It works once, for 24 hours."),
            ("password_changed", true) => ($"Zmieniono hasło do {name}", "Hasło do Twojego konta zostało zmienione. Jeśli to nie Ty, ustaw nowe przez „Nie pamiętam hasła” i powiadom administratora portalu."),
            ("password_changed", _) => ($"Your {name} password was changed", "The password to your account was changed. If this was not you, set a new one with \"I forgot my password\" and tell the portal administrator."),
            ("security_changed", true) => ($"Zmieniono zabezpieczenia konta w {name}", "Zmieniono sposób logowania na Twoje konto: kody, klucze passkey albo połączenie z Google. Jeśli to nie Ty, zmień hasło i powiadom administratora portalu."),
            ("security_changed", _) => ($"Your {name} account security was changed", "The way you sign in was changed: codes, passkeys or the Google connection. If this was not you, change your password and tell the portal administrator."),
            ("mfa_disabled", true) => ($"Wyłączono drugi krok logowania w {name}", "Administrator wyłączył drugi krok logowania na Twoim koncie i zakończył jego sesje. Zaloguj się i włącz go ponownie. Jeśli o to nie prosisz, powiadom administratora."),
            ("mfa_disabled", _) => ($"Two-step sign-in was turned off in {name}", "An administrator turned off two-step sign-in on your account and ended its sessions. Sign in and turn it on again. If you did not ask for this, tell the administrator."),
            ("recovery_used", true) => ($"Użyto kodu odzyskiwania w {name}", "Ktoś użył kodu odzyskiwania Twojego konta. Jeśli to nie Ty, zmień hasło i powiadom administratora portalu."),
            ("recovery_used", _) => ($"A recovery code was used in {name}", "Someone used a recovery code for your account. If this was not you, change your password and tell the portal administrator."),
            ("email_change", true) => ($"Potwierdź nowy adres w {name}", "Otwórz link, aby używać tego adresu do logowania. Działa raz, przez 24 godziny. Jeśli to nie Twoja prośba, zignoruj tę wiadomość."),
            ("email_change", _) => ($"Confirm your new address in {name}", "Open the link to use this address to sign in. It works once, for 24 hours. If you did not ask for this, ignore this message."),
            ("email_changed", true) => ($"Zmieniono adres e-mail konta w {name}", "Twoje konto ma teraz inny adres e-mail i tego już nie używa. Jeśli to nie Ty, od razu powiadom administratora portalu."),
            ("email_changed", _) => ($"Your {name} e-mail address was changed", "Your account now has a different e-mail address and no longer uses this one. If this was not you, tell the portal administrator right away."),
            ("account_deleted", true) => ($"Usunięto konto w {name}", "Twoje konto i jego dane zostały usunięte na prośbę zalogowanej osoby. Jeśli to nie Ty, powiadom administratora portalu."),
            ("account_deleted", _) => ($"Your {name} account was deleted", "Your account and its data were deleted at the request of the person signed in. If this was not you, tell the portal administrator."),
            ("backup_failed", true) => ($"{name} nie robi kopii zapasowych", "Ostatnia kopia zapasowa się nie udała albo proces kopii nie działa. Starsze kopie zostały bez zmian. Powód i listę kopii zobaczysz w portalu."),
            ("backup_failed", _) => ($"{name} is not making backups", "The last backup failed, or the backup process is not running. Older backups are untouched. The portal shows the reason and the list of backups."),
            ("test", true) => ($"Wiadomość próbna z {name}", "Poczta portalu działa."),
            ("test", _) => ($"Test message from {name}", "The portal's e-mail works."),
            _ => throw new InvalidOperationException($"Nieznany rodzaj wiadomości: {kind}"),
        };
        return (subject, link is null ? text + "\n" : $"{text}\n\n{link}\n");
    }
}
