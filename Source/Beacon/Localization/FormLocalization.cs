namespace Beacon.Localization;

public static class FormLocalization
{
    public static readonly string[] SupportedLanguages = ["en", "de", "fr", "nl", "pl", "es", "it", "pt", "ja"];

    public sealed record SubmissionStrings(
        string Subscribe,
        string Success,
        string ConsentText,
        string NamePlaceholder,
        string EmailPlaceholder,
        string PrivacyPolicy);

    private static readonly Dictionary<string, SubmissionStrings> SubmissionTable = new()
    {
        ["en"] = new(
            Subscribe: "Subscribe",
            Success: "Thanks for subscribing!",
            ConsentText: "I agree to receive emails and understand I can unsubscribe at any time.",
            NamePlaceholder: "Your full name",
            EmailPlaceholder: "you@example.com",
            PrivacyPolicy: "Privacy Policy"),

        ["de"] = new(
            Subscribe: "Abonnieren",
            Success: "Danke für deine Anmeldung!",
            ConsentText: "Ich erkläre mich damit einverstanden, E-Mails zu erhalten, und weiß, dass ich mich jederzeit abmelden kann.",
            NamePlaceholder: "Ihr vollständiger Name",
            EmailPlaceholder: "ihre@email.de",
            PrivacyPolicy: "Datenschutzerklärung"),

        ["fr"] = new(
            Subscribe: "S'abonner",
            Success: "Merci pour votre abonnement !",
            ConsentText: "J'accepte de recevoir des e-mails et je sais que je peux me désabonner à tout moment.",
            NamePlaceholder: "Votre nom complet",
            EmailPlaceholder: "vous@email.fr",
            PrivacyPolicy: "Politique de confidentialité"),

        ["nl"] = new(
            Subscribe: "Inschrijven",
            Success: "Bedankt voor uw inschrijving!",
            ConsentText: "Ik ga akkoord met het ontvangen van e-mails en begrijp dat ik me te allen tijde kan afmelden.",
            NamePlaceholder: "Uw volledige naam",
            EmailPlaceholder: "u@email.nl",
            PrivacyPolicy: "Privacybeleid"),

        ["pl"] = new(
            Subscribe: "Subskrybuj",
            Success: "Dziękujemy za subskrypcję!",
            ConsentText: "Zgadzam się na otrzymywanie e-maili i rozumiem, że mogę się wypisać w dowolnym momencie.",
            NamePlaceholder: "Twoje imię i nazwisko",
            EmailPlaceholder: "ty@email.pl",
            PrivacyPolicy: "Polityka prywatności"),

        ["es"] = new(
            Subscribe: "Suscribirse",
            Success: "¡Gracias por suscribirse!",
            ConsentText: "Acepto recibir correos electrónicos y entiendo que puedo darme de baja en cualquier momento.",
            NamePlaceholder: "Tu nombre completo",
            EmailPlaceholder: "tu@email.es",
            PrivacyPolicy: "Política de privacidad"),

        ["it"] = new(
            Subscribe: "Iscriviti",
            Success: "Grazie per l'iscrizione!",
            ConsentText: "Accetto di ricevere e-mail e capisco che posso annullare l'iscrizione in qualsiasi momento.",
            NamePlaceholder: "Il tuo nome completo",
            EmailPlaceholder: "tu@email.it",
            PrivacyPolicy: "Informativa sulla privacy"),

        ["pt"] = new(
            Subscribe: "Inscrever-se",
            Success: "Obrigado pela inscrição!",
            ConsentText: "Concordo em receber e-mails e entendo que posso cancelar a inscrição a qualquer momento.",
            NamePlaceholder: "Seu nome completo",
            EmailPlaceholder: "voce@email.com.br",
            PrivacyPolicy: "Política de privacidade"),

        ["ja"] = new(
            Subscribe: "登録する",
            Success: "登録ありがとうございます！",
            ConsentText: "メールの受信に同意します。いつでも登録解除できます。",
            NamePlaceholder: "お名前（フルネーム）",
            EmailPlaceholder: "example@email.jp",
            PrivacyPolicy: "プライバシーポリシー"),
    };

    public static SubmissionStrings GetSubmissionStrings(string? language)
    {
        var lang = Normalize(language);
        return SubmissionTable.TryGetValue(lang, out var t) ? t : SubmissionTable["en"];
    }

    public sealed record ConsentPageStrings(
        string Title,
        string Description,
        string SaveButton,
        string UnsubscribeButton,
        string PreferencesFor);

    private static readonly Dictionary<string, ConsentPageStrings> ConsentTable = new()
    {
        ["en"] = new(
            Title: "Email preferences",
            Description: "You're receiving these emails because you previously opted in. You can change that here.",
            SaveButton: "Save preferences",
            UnsubscribeButton: "Unsubscribe from all",
            PreferencesFor: "Preferences for:"),

        ["de"] = new(
            Title: "E-Mail-Einstellungen",
            Description: "Sie erhalten diese E-Mails, weil Sie sich zuvor angemeldet haben. Hier können Sie das ändern.",
            SaveButton: "Einstellungen speichern",
            UnsubscribeButton: "Von allem abmelden",
            PreferencesFor: "Einstellungen für:"),

        ["fr"] = new(
            Title: "Préférences e-mail",
            Description: "Vous recevez ces e-mails parce que vous vous êtes inscrit précédemment. Vous pouvez modifier cela ici.",
            SaveButton: "Enregistrer les préférences",
            UnsubscribeButton: "Se désabonner de tout",
            PreferencesFor: "Préférences pour :"),

        ["nl"] = new(
            Title: "E-mailvoorkeuren",
            Description: "Je krijgt deze e-mails omdat je je eerder hebt aangemeld. Je kunt hier je voorkeuren aanpassen.",
            SaveButton: "Voorkeuren opslaan",
            UnsubscribeButton: "Alles afmelden",
            PreferencesFor: "Voorkeuren voor:"),

        ["pl"] = new(
            Title: "Preferencje e-mail",
            Description: "Otrzymujesz te e-maile, ponieważ wcześniej wyraziłeś zgodę. Możesz to zmienić tutaj.",
            SaveButton: "Zapisz preferencje",
            UnsubscribeButton: "Wypisz się ze wszystkiego",
            PreferencesFor: "Preferencje dla:"),

        ["es"] = new(
            Title: "Preferencias de correo",
            Description: "Recibe estos correos porque se suscribió anteriormente. Puede cambiar eso aquí.",
            SaveButton: "Guardar preferencias",
            UnsubscribeButton: "Cancelar todas las suscripciones",
            PreferencesFor: "Preferencias para:"),

        ["it"] = new(
            Title: "Preferenze email",
            Description: "Ricevi queste email perché ti sei iscritto in precedenza. Puoi modificarlo qui.",
            SaveButton: "Salva preferenze",
            UnsubscribeButton: "Annulla iscrizione a tutto",
            PreferencesFor: "Preferenze per:"),

        ["pt"] = new(
            Title: "Preferências de email",
            Description: "Você recebe esses e-mails porque se inscreveu anteriormente. Você pode alterar isso aqui.",
            SaveButton: "Salvar preferências",
            UnsubscribeButton: "Cancelar inscrição de tudo",
            PreferencesFor: "Preferências para:"),

        ["ja"] = new(
            Title: "メール設定",
            Description: "以前にオプトインされたためメールをお送りしています。こちらで変更できます。",
            SaveButton: "設定を保存",
            UnsubscribeButton: "すべて配信停止",
            PreferencesFor: "設定対象:"),
    };

    public static ConsentPageStrings GetConsentPageStrings(string? language)
    {
        var lang = Normalize(language);
        return ConsentTable.TryGetValue(lang, out var t) ? t : ConsentTable["en"];
    }

    public sealed record StatusStrings(
        string ExpiredTitle, string ExpiredMsg,
        string InvalidTitle, string InvalidMsg,
        string ProcessedTitle, string ProcessedMsg,
        string UnsubTitle, string UnsubMsgPrefix,
        string UpdatedTitle, string UpdatedOptOutPrefix, string UpdatedOptInPrefix,
        string SuccessTitle, string SuccessMsg,
        string ConfirmedTitle, string ConfirmedMsg,
        string ArchivedTitle, string ArchivedMsg);

    private static readonly Dictionary<string, StatusStrings> StatusTable = new()
    {
        ["en"] = new(
            "Link expired", "This link has expired. Use the link in a more recent email.",
            "Invalid link", "This link is invalid. Use the link from your email.",
            "Already processed", "Your preferences have already been updated using this link.",
            "Unsubscribed", "You have been unsubscribed from:",
            "Preferences updated", "Unsubscribed from:", "You're still subscribed to:",
            "Success", "Your preferences have been updated.",
            "Subscription confirmed", "Your subscription has been confirmed. You're now opted in.",
            "No longer available", "This subscription list has been closed, so preferences can no longer be changed. No further emails will be sent."),

        ["de"] = new(
            "Link abgelaufen", "Dieser Link ist abgelaufen. Verwenden Sie den Link in einer aktuelleren E-Mail.",
            "Ungültiger Link", "Dieser Link ist ungültig. Verwenden Sie den Link aus Ihrer E-Mail.",
            "Bereits bearbeitet", "Ihre Einstellungen wurden bereits über diesen Link aktualisiert.",
            "Abgemeldet", "Sie wurden abgemeldet von:",
            "Einstellungen aktualisiert", "Abgemeldet von:", "Noch angemeldet für:",
            "Erfolg", "Ihre Einstellungen wurden aktualisiert.",
            "Anmeldung bestätigt", "Ihre Anmeldung wurde bestätigt. Sie sind jetzt eingetragen.",
            "Nicht mehr verfügbar", "Diese Verteilerliste wurde geschlossen, Einstellungen können nicht mehr geändert werden. Es werden keine weiteren E-Mails versendet."),

        ["fr"] = new(
            "Lien expiré", "Ce lien a expiré. Utilisez le lien contenu dans un e-mail plus récent.",
            "Lien invalide", "Ce lien est invalide. Utilisez le lien contenu dans votre e-mail.",
            "Déjà traité", "Vos préférences ont déjà été mises à jour via ce lien.",
            "Désabonné", "Vous avez été désabonné de :",
            "Préférences mises à jour", "Désabonné de :", "Toujours abonné à :",
            "Succès", "Vos préférences ont été mises à jour.",
            "Abonnement confirmé", "Votre abonnement a été confirmé. Vous êtes maintenant inscrit.",
            "Plus disponible", "Cette liste de diffusion a été fermée, les préférences ne peuvent plus être modifiées. Aucun autre e-mail ne sera envoyé."),

        ["nl"] = new(
            "Link verlopen", "Deze link is verlopen. Gebruik de link in een recentere e-mail.",
            "Ongeldige link", "Deze link is ongeldig. Gebruik de link uit je e-mail.",
            "Reeds verwerkt", "Je voorkeuren zijn al bijgewerkt via deze link.",
            "Afgemeld", "Je bent afgemeld voor:",
            "Voorkeuren bijgewerkt", "Afgemeld voor:", "Nog aangemeld voor:",
            "Succes", "Je voorkeuren zijn bijgewerkt.",
            "Inschrijving bevestigd", "Je inschrijving is bevestigd. Je bent nu aangemeld.",
            "Niet meer beschikbaar", "Deze verzendlijst is gesloten, voorkeuren kunnen niet meer worden gewijzigd. Er worden geen e-mails meer verstuurd."),

        ["pl"] = new(
            "Link wygasł", "Ten link wygasł. Użyj linku z nowszej wiadomości e-mail.",
            "Nieprawidłowy link", "Ten link jest nieprawidłowy. Użyj linku z wiadomości e-mail.",
            "Już przetworzono", "Twoje preferencje zostały już zaktualizowane przy użyciu tego linku.",
            "Wypisano", "Wypisano z:",
            "Zaktualizowano preferencje", "Wypisano z:", "Nadal subskrybowany do:",
            "Sukces", "Twoje preferencje zostały zaktualizowane.",
            "Subskrypcja potwierdzona", "Twoja subskrypcja została potwierdzona. Jesteś teraz zapisany.",
            "Już niedostępne", "Ta lista wysyłkowa została zamknięta, nie można już zmieniać preferencji. Nie będą wysyłane kolejne wiadomości."),

        ["es"] = new(
            "Enlace caducado", "Este enlace ha caducado. Utilice el enlace de un correo más reciente.",
            "Enlace inválido", "Este enlace no es válido. Utilice el enlace de su correo.",
            "Ya procesado", "Sus preferencias ya han sido actualizadas usando este enlace.",
            "Dado de baja", "Se ha dado de baja de:",
            "Preferencias actualizadas", "Dado de baja de:", "Suscrito todavía a:",
            "Éxito", "Sus preferencias han sido actualizadas.",
            "Suscripción confirmada", "Su suscripción ha sido confirmada. Ya está registrado.",
            "Ya no disponible", "Esta lista de correo se ha cerrado, por lo que ya no se pueden cambiar las preferencias. No se enviarán más correos."),

        ["it"] = new(
            "Link scaduto", "Questo link è scaduto. Utilizza il link di un'e-mail più recente.",
            "Link non valido", "Questo link non è valido. Utilizza il link contenuto nella tua e-mail.",
            "Già elaborato", "Le tue preferenze sono già state aggiornate tramite questo link.",
            "Disiscritto", "Hai annullato l'iscrizione a:",
            "Preferenze aggiornate", "Disiscritto da:", "Ancora iscritto a:",
            "Successo", "Le tue preferenze sono state aggiornate.",
            "Iscrizione confermata", "La tua iscrizione è stata confermata. Sei ora registrato.",
            "Non più disponibile", "Questa lista di distribuzione è stata chiusa, le preferenze non possono più essere modificate. Non verranno inviate altre email."),

        ["pt"] = new(
            "Link expirado", "Este link expirou. Use o link de um e-mail mais recente.",
            "Link inválido", "Este link é inválido. Use o link do seu e-mail.",
            "Já processado", "Suas preferências já foram atualizadas usando este link.",
            "Desinscrito", "Você foi desinscrito de:",
            "Preferências atualizadas", "Desinscrito de:", "Ainda inscrito em:",
            "Sucesso", "Suas preferências foram atualizadas.",
            "Assinatura confirmada", "Sua assinatura foi confirmada. Agora você está inscrito.",
            "Já não disponível", "Esta lista de distribuição foi encerrada, pelo que as preferências já não podem ser alteradas. Não serão enviados mais emails."),

        ["ja"] = new(
            "リンクの期限切れ", "このリンクは有効期限が切れています。最新のメールのリンクをご利用ください。",
            "無効なリンク", "このリンクは無効です。メールに記載されたリンクをご利用ください。",
            "処理済み", "このリンクを使用して設定はすでに更新されています。",
            "配信停止完了", "以下の配信を停止しました：",
            "設定を更新しました", "配信停止：", "引き続きご登録中：",
            "成功", "設定が更新されました。",
            "登録確認完了", "ご登録が確認されました。オプトインが完了しました。",
            "利用できません", "この配信リストは終了したため、設定を変更できません。今後メールが送信されることはありません。"),
    };

    public static StatusStrings GetStatusStrings(string? language)
    {
        var lang = Normalize(language);
        return StatusTable.TryGetValue(lang, out var t) ? t : StatusTable["en"];
    }

    public sealed record SurveyStrings(string Question, string Submit, string Thanks, string Unavailable, string Retry);

    public static SurveyStrings GetSurveyStrings(string? language) => Normalize(language) switch
    {
        "de" => new("Warum melden Sie sich ab? (optional)", "Feedback senden", "Danke für Ihr Feedback.", "Die Umfrage ist nicht mehr verfügbar.", "Feedback konnte nicht gespeichert werden. Versuchen Sie es erneut."),
        "fr" => new("Pourquoi vous désabonnez-vous ? (facultatif)", "Envoyer la réponse", "Merci pour votre réponse.", "Le sondage est terminé.", "La réponse n’a pas été enregistrée. Réessayez."),
        "nl" => new("Waarom schrijft u zich uit? (optioneel)", "Feedback verzenden", "Bedankt voor uw feedback.", "De enquête is gesloten.", "Opslaan is mislukt. Probeer het opnieuw."),
        "pl" => new("Dlaczego rezygnujesz z subskrypcji? (opcjonalnie)", "Wyślij odpowiedź", "Dziękujemy za odpowiedź.", "Ankieta jest już niedostępna.", "Nie udało się zapisać odpowiedzi. Spróbuj ponownie."),
        "es" => new("¿Por qué cancelas tu suscripción? (opcional)", "Enviar respuesta", "Gracias por tu respuesta.", "La encuesta ya no está disponible.", "No se pudo guardar la respuesta. Inténtalo de nuevo."),
        "it" => new("Perché annulli l’iscrizione? (facoltativo)", "Invia risposta", "Grazie per la risposta.", "Il sondaggio è chiuso.", "Salvataggio della risposta non riuscito. Riprova."),
        "pt" => new("Por que cancelou a inscrição? (opcional)", "Enviar resposta", "Agradecemos a sua resposta.", "O questionário já não está disponível.", "Não foi possível guardar a resposta. Tente novamente."),
        "ja" => new("登録を解除した理由を教えてください（任意）", "回答を送信", "ご回答ありがとうございます。", "アンケートは終了しました。", "回答を保存できませんでした。もう一度お試しください。"),
        _ => new("Why did you unsubscribe? (optional)", "Send feedback", "Thanks for your feedback.", "The survey is closed.", "Feedback could not be saved. Try again.")
    };

    public static string GetUnavailableMessage(string? language) => Normalize(language) switch
    {
        "de" => "Dieses Formular ist derzeit nicht verfügbar.",
        "fr" => "Ce formulaire est actuellement indisponible.",
        "es" => "Este formulario no está disponible actualmente.",
        "nl" => "Dit formulier is momenteel niet beschikbaar.",
        "pl" => "Ten formularz jest obecnie niedostępny.",
        "it" => "Questo modulo non è attualmente disponibile.",
        "pt" => "Este formulário não está disponível no momento.",
        "ja" => "このフォームは現在利用できません。",
        _ => "This form is currently unavailable.",
    };

    // Allowlist: the result is rendered into HTML attributes.
    public static string Normalize(string? language) =>
        language?.ToLowerInvariant() is { } lang && SupportedLanguages.Contains(lang) ? lang : "en";
}
