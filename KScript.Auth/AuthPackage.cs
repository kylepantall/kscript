using KScript.Metadata;
using KScript.Runtime;

using A = KScript.Metadata.AttributeInfo;
using K = KScript.Metadata.AttributeKind;

namespace KScript.Auth
{
    /// <summary>
    /// The request's session as <c>$session</c>: values kept between requests by the session cookie, such as a cart
    /// or a message flashed before a redirect.
    /// </summary>
    public sealed class SessionValue : IKObject
    {
        public SessionValue(AuthRequest auth) => Auth = auth;

        /// <summary>The request's sign-in state, or null outside kscript serve.</summary>
        public AuthRequest Auth { get; }

        public string TypeName => AuthPackage.SessionType;

        public string ToText() => Auth?.SessionId != null ? "a session" : "no session";

        public override string ToString() => ToText();

        /// <summary>The session's own facts: <c>$session.token</c>. Values kept in it are read with <c>->get(key)</c>.</summary>
        public bool TryGetMember(string name, out object value)
        {
            value = null;
            if (name != "token") return false;
            value = (Auth ?? throw new KScriptException("$session.token works while kscript serve handles a request.", ErrorTypes.Context)).CsrfToken;
            return true;
        }

        public bool TryCallMethod(CallContext call, string name, out object result)
        {
            result = null;
            return false;
        }

        internal object Invoke(CallContext c, string name)
        {
            AuthRequest auth = Auth ?? throw c.Error($"$session{c.Display} works while kscript serve handles a request.", ErrorTypes.Context);
            switch (name)
            {
                case "get": return auth.Has(Key(c)) ? auth.Get(Key(c)) : c.Arg(1);
                case "has": return auth.Has(Key(c));
                case "set": auth.Put(Key(c), c.Arg(1)); return c.Arg(1);
                case "flash": auth.Flash(Key(c), c.Arg(1)); return c.Arg(1);
                case "remove": return auth.Forget(Key(c));
                case "pull":
                {
                    string key = Key(c);
                    if (!auth.Has(key)) return c.Arg(1);
                    object value = auth.Get(key);
                    auth.Forget(key);
                    return value;
                }
                case "clear": return (double)auth.Clear();
                case "all": return auth.All();
                case "regenerate": auth.Regenerate(); return null;
                default: throw c.Error($"$session has no method ->{name}().", ErrorTypes.Name);
            }
        }

        private static string Key(CallContext c)
        {
            string key = c.Str(0);
            if (string.IsNullOrEmpty(key) || key.StartsWith('_')) throw c.Error($"'{key}' can't be a session key. Use a name such as 'cart' (names starting with _ are kept for KScript.Auth).", ErrorTypes.Argument);
            return key;
        }

        internal static readonly (string Name, string Params, string Description, string Returns)[] Methods =
        {
            ("get", "key, default?", "The value kept under a key, or default (null).", KType.Any),
            ("has", "key", "True when a value is kept under the key.", KType.Bool),
            ("set", "key, value", "Keeps a value in the session, for this request and the ones after it. It starts a session (and sends its cookie) if there isn't one.", KType.Any),
            ("flash", "key, value", "Keeps a value for this request and the next one only: a message to show after a redirect, or the form's input to fill it in again.", KType.Any),
            ("remove", "key", "Removes a value. True when it was there.", KType.Bool),
            ("pull", "key, default?", "The value kept under a key, which is then removed: a one-time value such as a code. default (null) when it isn't there.", KType.Any),
            ("clear", "", "Removes every value, keeping the session (and who is signed in). Returns how many there were.", KType.Number),
            ("all", "", "Every value in the session, as a map.", KType.Map),
            ("regenerate", "", "Gives the session a new id, keeping its values. @login() does this for you.", KType.Null),
        };

        internal static readonly (string Name, string Type, string Description)[] Fields =
        {
            ("token", KType.String, "The session's CSRF token, which forms send back as _token. Same as @csrf_token()."),
        };
    }

    /// <summary>
    /// KScript.Auth: signing people in to a <c>kscript serve</c> app. Users with argon2id password hashes, cookie
    /// sessions with safe defaults, the auth, guest and csrf middleware (in KScript.Http), sign-in rate limits,
    /// password reset tokens and API tokens.
    /// </summary>
    public sealed class AuthPackage : KScriptPackage
    {
        public const string SessionType = KType.Session;
        public const string UsersType = KType.Users;

        public override string Name => "KScript.Auth";

        public override string Description => "Sign-in for kscript serve apps: users, sessions, the auth and guest middleware, CSRF, password resets and API tokens.";

        /// <summary>The request's sign-in state, or an error when there is no request.</summary>
        internal static AuthRequest Need(CallContext c) =>
            AuthRequest.Current(c.Host) ?? throw c.Error($"{c.Display} works while kscript serve handles a request (in a route's controller, middleware or a page).", ErrorTypes.Context);

        /// <summary>The app's sign-in state for a call: the request's app, else the one for the script's folder.</summary>
        /// <summary>A script KScript.Auth ships, from its embedded resources.</summary>
        private static string Embedded(string name)
        {
            using Stream stream = typeof(AuthPackage).Assembly.GetManifestResourceStream("KScript.Auth.Sources." + name)
                ?? throw new InvalidOperationException($"KScript.Auth is missing its script {name}.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        /// <summary>The users in the app's users folder, read from the files whichever store http.auth.users picks.</summary>
        private static List<object> FileUsers(AuthApp app)
        {
            (string data, _) = AuthApp.StorageFolders(app.Root, app.Name, app.Settings);
            return new FileRecordStore(Path.Combine(data, "users")).All().Select(kv =>
            {
                var user = new Dictionary<string, object>(kv.Value, StringComparer.Ordinal) { ["id"] = kv.Key };
                // The files keep dates as text; as dates, they go into a model's date columns on every database.
                foreach (string field in new[] { "created_at", "updated_at", "email_verified_at" })
                {
                    if (user.GetValueOrDefault(field) is string text && Values.TryDate(text, out DateTime date)) user[field] = date;
                }
                return (object)user;
            }).ToList();
        }

        private static Provider.OidcProvider Provider(CallContext c) =>
            KScript.Auth.Provider.OidcProvider.For(App(c)) ?? throw new KScriptException("The app isn't a sign-in provider: set http.auth.provider in kscript.json.", ErrorTypes.Config);

        internal static AuthApp App(CallContext c) =>
            AuthRequest.Current(c.Host)?.App ?? AuthApp.ForFolder(c.Module?.Directory ?? c.Host.WorkingDirectory);

        /// <summary>A command that asks a model's policy: its first argument is an ability, its second the record or model.</summary>
        private static void AsksPolicy(CommandDefinition command)
        {
            command.Info.KeepsBareWords = true;
            command.Info.Role = CallableRole.Ability;
        }

        protected override void Register(PackageBuilder p)
        {
            foreach (var f in SessionValue.Fields)
                p.Field(SessionType, f.Name, f.Type, f.Description);
            foreach (var m in SessionValue.Methods)
                p.Method(SessionType, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((SessionValue)t).Invoke(c, m.Name));
            foreach (var m in UserStore.Methods)
                p.Method(UsersType, m.Name, m.Params, m.Description, m.Returns, (t, c) => ((UserStore)t).Invoke(c, m.Name));

            p.Variable("session", SessionType,
                "The request's session: values kept between requests by a cookie. $session->set('cart', $items), $session->get('cart'), and $session->flash('status', 'Saved') for a message after a redirect.",
                (i, m) => new SessionValue(AuthRequest.Current(i.Host)));

            p.Element(new ElementInfo("policy", "Says who may do what to a model's records. Each <fn> inside is an ability, named for what it allows (create, read, update, delete, or your own), that takes the user and then the record and returns true or false: `policy for Post { fn update(user: User, post: Post) => $user.id == $post.author_id }`. A user typed `User?` lets a guest reach the function with null; any other type turns a guest away first. `fn before(user)` runs ahead of every ability: true or false decides, null carries on. Keep one policy per model, in the project's policies folder, where @can finds it by the model's name.",
                ContentKind.Statements,
                new A("for", K.Text, "The model, or type, the policy is for.", true) { IsName = true },
                new A("description", K.Text, "What the policy is for, shown on hover."))
            {
                Role = ElementRole.Policy,
                Context = ElementContext.Script,
                Example = "<import package=\"KScript.Data\" /><model name=\"Note\"><field name=\"owner_id\" type=\"int\" /></model>\n<policy for=\"Note\">\n  <fn name=\"read\" params=\"user, note: Note\" value=\"$user != null and $user.id == $note.owner_id\" />\n</policy>",
            }, run =>
            {
                Policies.Declare(run);
                return null;
            });

            Injection.Authorizer = Policies.Authorize;

            AsksPolicy(p.Command("can", "ability, target", "True when the model's policy lets the user use the ability on a record: @can(update, $post). For an ability with no record yet, name the model: @can(create, Post). The user is the signed-in one, or null for a guest.",
                KType.Bool, c => Policies.Ask(c, Policies.AbilityName(c, c.Arg(0, "ability")), c.Arg(1, "target"), out _) == Verdict.Allowed,
                "<if test=\"@can(update, $post)\"><echo>Edit</echo></if>"));
            AsksPolicy(p.Command("cannot", "ability, target", "The opposite of @can: true when the policy doesn't let the user use the ability.",
                KType.Bool, c => Policies.Ask(c, Policies.AbilityName(c, c.Arg(0, "ability")), c.Arg(1, "target"), out _) != Verdict.Allowed,
                "<if test=\"@cannot(update, $post)\"><echo>Read only</echo></if>"));
            AsksPolicy(p.Command("authorize", "ability, target", "Stops unless the model's policy lets the user use the ability: a Forbidden error (403 in a route), or Unauthorized (401, or the sign-in page) for a guest the ability turns away. Returns the target, so it can be chained.",
                KType.Any, c =>
                {
                    Policies.Authorize(c, Policies.AbilityName(c, c.Arg(0, "ability")), c.Arg(1, "target"));
                    return c.Arg(1, "target");
                }, "<do>@authorize(update, $post)</do>"));
            // User and Guest go first: Ownable's relations name them. A project's own copy of each (kscript publish)
            // replaces it.
            p.Source("user.kscript", Embedded("user.kscript"), replaceable: true);
            p.Source("guest.kscript", Embedded("guest.kscript"), replaceable: true);
            p.Source("ownable.kscript", Embedded("ownable.kscript"), replaceable: true);
            KScript.Data.ModelInfo.OwnerMixin(Name, "Ownable");
            KScript.Data.ModelInfo.CurrentOwner = Owners.Of;
            KScript.Data.ModelInfo.OwnedScope = Owners.Adopt;
            p.Command("guest", "", "The browser's guest id: the key of its Guest (a uuid, unless your copy of Guest says otherwise), kept in a long-lived cookie (http.auth.guest_lifetime, a year by default) and made the first time it is read. Null once someone is signed in, and outside a request. Ownable records a guest makes belong to it.",
                KType.Any, c => Owners.Guest(c, create: true),
                "<echo>{ @guest() }</echo>");
            p.Command("acting_as_guest", "id?: any", "In a test, acts as a guest until the test ends, in the test and in routes it calls with @api(/...) or @visit(): @guest() is this id (a new one when it is left out), and no one is signed in until a request sends the session cookie of someone who signed in, as a browser would after sign-in. Returns the guest id.",
                KType.Any, c => Policies.ActAsGuest(c, c.Arg(0, "id")),
                "<do>@acting_as_guest()</do>");
            p.Command("acting_as", "user", "In a test, sets who @can, @authorize and @user() ask about until the test ends, in the test and in routes it calls with @api(/...): @acting_as($editor). Pass null to act as a guest.",
                KType.Any, c => Policies.ActAs(c.Host, Values.Unwrap(c.Arg(0, "user"))), "<do>@acting_as({ id: 1, role: 'editor' })</do>");

            p.Command("user", "", "The signed-in user (a map with id, email and the fields they registered with), or null for a guest. It comes from the session cookie, or from an API token (Authorization: Bearer).",
                KType.Map, c => Policies.User(c.Host),
                "<if test=\"@user() != null\"><echo>Hello { @user().email }</echo></if>");
            p.Command("has_passkeys", "", "True when this site has a configured passkey origin.", KType.Bool,
                c => App(c).Settings.PasskeyOrigin != null,
                "<if test=\"@has_passkeys()\"><button type=\"button\" passkey=\"login\">Sign in with a passkey</button></if>");
            p.Command("passkeys", "", "Lists the signed-in session user's passkeys for this site: each one's id, created_at, last_used_at (null until it signs in) and synced (true for a passkey that is backed up, such as one in a password manager).", KType.List,
                c => Passkeys.List(Need(c)),
                "<for each=\"key\" in=\"@passkeys()\"><echo>{ $key.created_at }</echo></for>");
            p.Command("revoke_passkey", "id", "Revokes one of the signed-in session user's passkeys by its id. True when it was removed.", KType.Bool,
                c => Passkeys.Revoke(Need(c), c.Str(0)),
                "<do>@revoke_passkey($id)</do>");
            p.Command("is_confirmed", "within?: duration",
                "True when the signed-in user signed in or checked their passkey within this long (http.auth.confirm_within, or 5 minutes, by default). Ask for a passkey check before something that can't be undone, such as deleting the account.",
                KType.Bool, c =>
                {
                    double within = c.Arg(0, "within") is { } given ? Duration.Seconds(given, "@is_confirmed()") : App(c).Settings.ConfirmWithin ?? 300;
                    return Need(c).SessionUser != null && Need(c).ConfirmedWithin(within);
                },
                "<if test=\"!@is_confirmed()\"><button type=\"button\" passkey=\"login\">Confirm it's you</button></if>");
            p.Command("passkey", "action, step, body",
                "Runs one step of a passkey ceremony from one of the app's own POST routes, as /_ks/passkeys/{action}/{step} does: action is login, register or signup, step is options or verify, and body is the JSON the browser sent. Gives the answer for the browser as a map. A failed check throws (Forbidden, Validation or Unauthorized).",
                KType.Map, c => Values.ParseJson(Passkeys.Handle(Need(c), c.Str(0), c.Str(1), Values.ToStr(c.Arg(2, "body") ?? string.Empty))),
                "<let name=\"options\" value=\"@passkey('login', 'options', $request.body)\" />");
            p.Command("oidc_interaction", "uid",
                "The sign-in step an app sent this browser to (http.auth.provider), for the page at {interaction}/{uid}: uid, prompt (login or consent), client_id, client_name, return_host, scopes, ui_locales, login_hint and resume, the address to send the browser to once the step is done. Null unless this browser started it and it hasn't run out.",
                KType.Map, c => Provider(c).Interaction(Need(c), c.Str(0)),
                "<let name=\"sign_in\" value=\"@oidc_interaction($params.uid)\" />");
            p.Command("oidc_consent", "uid, allow: bool",
                "Answers a consent step: allow lets the app see what it asked for, from now on; otherwise the app is told access_denied. Gives the address to send the browser to next, or null when the step isn't this browser's.",
                KType.String, c => Provider(c).Consent(Need(c), c.Str(0), Values.Truthy(c.Arg(1, "allow"))),
                "<let name=\"next\" value=\"@oidc_consent($params.uid, allow: $form.decision == 'allow')\" />");
            p.Command("oidc_abort", "uid",
                "Ends a sign-in step without signing in: the app is told access_denied. Gives the address to send the browser to next, or null.",
                KType.String, c => Provider(c).Abort(Need(c), c.Str(0)),
                "<let name=\"next\" value=\"@oidc_abort($params.uid)\" />");
            p.Command("oidc_connections", "",
                "The apps the signed-in user has let sign them in, newest first: client_id, client_name, scopes, granted_at and last_used_at (seconds since 1970).",
                KType.List, c => Provider(c).Connections(Provider(c).SubjectOf(Need(c).SessionUser)),
                "<for each=\"app\" in=\"@oidc_connections()\"><echo>{ $app.client_name }</echo></for>");
            p.Command("oidc_disconnect", "client_id",
                "Takes an app's access away from the signed-in user: the app's tokens stop working at once, and it asks again next time. True when it had access.",
                KType.Bool, c => Provider(c).Disconnect(Provider(c).SubjectOf(Need(c).SessionUser), c.Str(0)),
                "<do>@oidc_disconnect($form.client_id)</do>");
            p.Command("oidc_account_deleted", "user",
                "Call as a user's account is deleted: their app grants go, and each app with an account_deletion_uri is sent a signed account-purged notice, retried until it answers. Gives how many notices were queued.",
                KType.Number, c => (double)Provider(c).AccountDeleted(Provider(c).SubjectOf(c.Arg(0, "user") as Dictionary<string, object>
                    ?? throw new KScriptException("@oidc_account_deleted() needs the user, a map with its fields.", ErrorTypes.Argument))),
                "<do>@oidc_account_deleted($user)</do>");
            p.Command("oidc_subscriptions", "user, blocking_only?: bool",
                "Asks each app with a subscriptions_uri which subscriptions the user has there, all at once, before their account is deleted: one map per app with client_id, client_name, blocking, checked (false when the app couldn't be asked), subscriptions (name, store, renews, ends_at, manage_url) and blocks (it has block_deletion_with_subscriptions and one still renews). blocking_only asks only those apps.",
                KType.List, c => Provider(c).Subscriptions(Provider(c).SubjectOf(c.Arg(0, "user") as Dictionary<string, object>
                    ?? throw new KScriptException("@oidc_subscriptions() needs the user, a map with its fields.", ErrorTypes.Argument)),
                    c.Bool(1, false) || Values.Truthy(c.Named.GetValueOrDefault("blocking_only"))),
                "<let name=\"held\" value=\"@oidc_subscriptions(@user(), blocking_only: true)->filter(fn(app) => $app.blocks)\" />");
            p.Command("oidc_data_exports", "user",
                "Asks each app with a data_export_uri for a copy of what it holds about the user, all at once, for their data download: one map per app with client_id, client_name, included (false when the app couldn't be asked within 30 seconds or didn't answer with a JSON object) and data, the object it answered with.",
                KType.List, c => Provider(c).DataExports(Provider(c).SubjectOf(c.Arg(0, "user") as Dictionary<string, object>
                    ?? throw new KScriptException("@oidc_data_exports() needs the user, a map with its fields.", ErrorTypes.Argument))),
                "<let name=\"apps\" value=\"@oidc_data_exports(@user())\" />");
            p.Command("openid_start", "return_to?: string, params?: map",
                "Starts signing someone in with another site's account (http.auth.sign_in_with): keeps a fresh state, nonce and PKCE verifier in the session, and gives the provider's address to redirect the browser to. return_to is where @openid_finish() sends them back to (a path on this site; anything else is /); params adds to the provider's query, such as { ui_locales: 'fr' }.",
                KType.String, c => OpenIdClient.For(App(c)).Start(Need(c), AuthApp.Text(c.Arg(0, "return_to")), c.Arg(1, "params") as Dictionary<string, object>),
                "<return value=\"@redirect(@openid_start($query.return_to))\" />");
            p.Command("openid_finish", "",
                "Finishes signing in with another site's account, on the redirect_uri route: checks the state, swaps the code for an ID token and checks its signature, issuer, audience, times and nonce. Gives status (signed_in, declined, expired or failed), sub, name, email and claims (signed_in only), error (what went wrong) and return_to (the path @openid_start() was given). It doesn't sign anyone in: find or add your user by sub, then @login() them.",
                KType.Map, c => OpenIdClient.For(App(c)).Finish(Need(c)),
                "<let name=\"result\" value=\"@openid_finish()\" />");
            p.Command("openid_logout_url", "id_token?: string",
                "The other site's sign-out address, to redirect to after @logout() so the person is signed out there too, coming back to logout_redirect_uri. Null when the provider has none.",
                KType.String, c => OpenIdClient.For(App(c)).LogoutUrl(AuthApp.Text(c.Arg(0, "id_token"))),
                "<return value=\"@redirect(@openid_logout_url() ?? '/')\" />");
            p.Command("openid_notice", "body: string",
                "Checks a signed notice (a security event token, application/secevent+jwt) the sign-in provider posted, such as when an account there is deleted. Gives event (purged, with sub, the account that is gone; or verification, the provider's dry run) and error null; or error (invalid_request, authentication_failed, invalid_issuer or invalid_audience) and description, to answer 400 with.",
                KType.Map, c => OpenIdClient.For(App(c)).Notice(AuthApp.Text(c.Arg(0, "body"))),
                "<let name=\"notice\" value=\"@openid_notice($body)\" />");
            p.Command("openid_question", "body: string",
                "Checks a question the sign-in provider posted about one person (application/jwt): a data-export-query+jwt, asking what the app holds about them for their data download, or a subscriptions-query+jwt, asking what they are subscribed to before their account is deleted. Gives question (data_export or subscriptions) and sub, the account asked about, and error null; or error (invalid_request, authentication_failed, invalid_issuer or invalid_audience) and description, to answer 400 with.",
                KType.Map, c => OpenIdClient.For(App(c)).Question(AuthApp.Text(c.Arg(0, "body"))),
                "<let name=\"asked\" value=\"@openid_question($body)\" />");
            p.Command("is_signed_in", "", "True when someone is signed in (by the session or an API token).", KType.Bool,
                c => Policies.User(c.Host) != null,
                "<if test=\"@is_signed_in()\"><echo>Welcome back</echo></if>");
            p.Command("login", "user, remember?: bool",
                "Signs a user in: the session gets a new id and the user. remember keeps them signed in for http.auth.remember (30 days) after the browser closes. The user is a map with an id: from @register(), @users()->find(), or a store of your own.",
                KType.Map, c => Need(c).Login(c.Arg(0, "user"), c.Bool(1, false) || Values.Truthy(c.Named.GetValueOrDefault("remember"))),
                "<do>@login($user, remember: true)</do>");
            p.Command("logout", "everywhere?: bool", "Signs out: the session ends and its cookie is removed. everywhere ends the user's sessions on every device.",
                KType.Null, c =>
                {
                    Need(c).Logout(c.Bool(0, false) || Values.Truthy(c.Named.GetValueOrDefault("everywhere")));
                    return null;
                }, "<do>@logout()</do>");
            p.Command("attempt", "email, password, remember?: bool, session?: bool",
                "Signs someone in with an email and password: returns the user, or null when they don't match. session: false only checks them, for an API that answers with a token instead of a cookie. After http.auth.attempts (5) failures for the same email and address in http.auth.lockout (a minute), it throws a TooManyRequests error that says how long to wait (kscript serve answers it with 429).",
                KType.Map, Attempt,
                "<let name=\"user\" value=\"@attempt($form.email, $form.password, remember: $form.remember)\" />");
            p.Command("register", "email, password, fields...: User",
                "Adds a user and returns it (without signing them in). The email and password are checked by the email and password types, with your project's rules (\"types\": { \"password\": { \"min\": 12 } } in kscript.json); a problem, or an email that is taken, is a Validation error naming the field. The password is kept only as an argon2id hash. Other named values are kept as the user's fields.",
                KType.Map, c => new UserStore(App(c)).Register(c, c.Arg(0, "email"), c.Arg(1, "password"), UserStore.Fields(c, 2)),
                "<let name=\"user\" value=\"@register($form.email, $form.password, name: $form.name)\" />");
            p.Command("users", "", "The app's users, kept in its data folder: ->find(id), ->find_email(email), ->all(), ->count(), ->verify(email, password), ->update(id, ...), ->set_password(id, password), ->delete(id).",
                UsersType, c => new UserStore(App(c)),
                "<echo>{ @users()->count() } people have signed up</echo>");
            p.Command("file_users", "",
                "The users kept as files in the app's data folder, as before http.auth.users kept them in a model: each with its id, password_hash and its created_at and updated_at as dates. For a migration's Run block that copies them into the User model with the ids they had.",
                KType.List, c => FileUsers(App(c)),
                "<echo>{ @file_users()->count() } people signed up before the users moved into a model</echo>");
            p.Command("csrf_token", "", "The session's CSRF token. Forms send it back as _token, and scripts as an X-CSRF-Token header.",
                KType.String, c => Need(c).CsrfToken,
                "<meta name=\"csrf-token\" content=\"{ @csrf_token() }\" />");
            p.Command("csrf_field", "", "A hidden form field holding the CSRF token: write {! @csrf_field() } inside each <form method=\"post\">.",
                KType.String, c => $"<input type=\"hidden\" name=\"_token\" value=\"{Values.HtmlEscape(Need(c).CsrfToken)}\">",
                "<form method=\"post\" action=\"/login\">{! @csrf_field() }</form>");
            p.Command("intended", "default?", "Where to go after signing in: the page the auth middleware sent someone away from, else default (http.auth.home, /). It is always a path on this site.",
                KType.String, c => Need(c).Intended(c.Has(0, "default") ? AuthApp.Text(c.Arg(0, "default")) : null),
                "<return value=\"@redirect(@intended())\" />");
            p.Command("reset_token", "email",
                "Starts a password reset: a token to put in a link you email to the person, or null when no user has that email. It works once, for http.auth.reset_lifetime (an hour), and a new one replaces the last. Tell the person the same thing either way, so the page doesn't show who has an account.",
                KType.String, ResetToken,
                "<let name=\"token\" value=\"@reset_token($form.email)\" />");
            p.Command("reset_password", "token, password",
                "Finishes a password reset: gives the token's user the new password (checked by the password type) and ends their sessions. Returns the user, or null when the token is wrong, used or too old.",
                KType.Map, ResetPassword,
                "<let name=\"user\" value=\"@reset_password($form.token, $form.password)\" />");
            p.Command("verification_token", "user, expires?: duration",
                "A token that proves a user owns their email address, to put in the link of a verify-your-email message: @route('verification.verify', token: @verification_token($user)). It is signed with the app's secret (KSCRIPT_SECRET), names the user and their email, and works until expires (an hour by default), or until their email changes. Nothing is kept: @verify_email() checks it.",
                KType.String, VerificationToken,
                "<let name=\"token\" value=\"@verification_token(@user(), expires: 24h)\" />");
            p.Command("verify_email", "token",
                "Finishes email verification: sets the token's user's email_verified_at to now and returns the user, or null when the token is wrong, has run out, or was made for an email the user no longer has. A user who is already verified keeps the time they were first verified. The verified middleware lets only verified users through.",
                KType.Map, VerifyEmail,
                "<let name=\"user\" value=\"@verify_email($token)\" />");
            p.Command("api_token", "user, name?, expires?: duration",
                "Makes an API token for a user and returns it. Show it once: only its hash is kept. Requests that send it as Authorization: Bearer <token> are signed in as the user (the auth middleware lets them through). expires is how long it works for, such as 30d; by default it lasts until it is revoked.",
                KType.String, ApiToken,
                "<let name=\"token\" value=\"@api_token(@user(), name: 'laptop')\" />");
            p.Command("api_tokens", "user", "A user's API tokens, without the tokens themselves: [{ id, name, created_at, last_used_at, expires_at }].",
                KType.List, c => Tokens(App(c), UserStore.IdOf(c.Arg(0, "user") ?? AuthRequest.Current(c.Host)?.User, "@api_tokens()")),
                "<for each=\"t\" in=\"@api_tokens(@user())\"><echo>{ $t.name }</echo></for>");
            p.Command("revoke_token", "token, user?", "Revokes an API token, given as the token or its id (from @api_tokens()). With user, only a token of theirs is revoked, so a page can let people revoke their own. True if there was one.",
                KType.Bool, c => Revoke(App(c), c.Str(0), c.Has(1, "user") && c.Arg(1, "user") != null ? UserStore.IdOf(c.Arg(1, "user"), "@revoke_token()") : null),
                "<do>@revoke_token($id)</do>");

            // A user has the fields they registered with too (name: ...), so these are the ones every user has.
            const string user = "{ id: string, email: email, email_verified_at: date, created_at: string, updated_at: string }";
            p.ResultShapes(
                ("@user", user),
                ("@attempt", user),
                ("@register", user),
                ("@login", user),
                ("@reset_password", user),
                ("@verify_email", user),
                ("@api_tokens", "{ id: string, name: string, created_at: string, last_used_at: string, expires_at: string }[]"));

            p.Examples(
                ("session->get", "<echo>{ $session->get('cart', default: []) }</echo>"),
                ("session->has", "<if test=\"$session->has('cart')\"><echo>You have a cart</echo></if>"),
                ("session->set", "<do>$session->set('theme', 'dark')</do>"),
                ("session->flash", "<do>$session->flash('status', 'Your profile was saved.')</do>"),
                ("session->remove", "<do>$session->remove('cart')</do>"),
                ("session->all", "<echo>{ $session->all() }</echo>"),
                ("session->pull", "<let name=\"code\" value=\"$session->pull('login_code')\" />"),
                ("session->clear", "<do>$session->clear()</do>"),
                ("session->regenerate", "<do>$session->regenerate()</do>"),
                ("session.token", "<echo>{ $session.token }</echo>"),
                ("users->find", "<let name=\"user\" value=\"@users()->find($id)\" />"),
                ("users->find_email", "<let name=\"user\" value=\"@users()->find_email('joan@example.com')\" />"),
                ("users->all", "<for each=\"u\" in=\"@users()->all()\"><echo>{ $u.email }</echo></for>"),
                ("users->count", "<echo>{ @users()->count() }</echo>"),
                ("users->verify", "<let name=\"user\" value=\"@users()->verify($email, $password)\" />"),
                ("users->update", "<do>@users()->update($user.id, name: 'Joan Clarke')</do>"),
                ("users->set_password", "<do>@users()->set_password($user.id, $form.password)</do>"),
                ("users->delete", "<do>@users()->delete($user.id)</do>"));
        }

        private static object Attempt(CallContext c)
        {
            AuthRequest auth = Need(c);
            bool session = !c.Has(3, "session") || Values.Truthy(c.Arg(3, "session"));
            object email = c.Arg(0, "email");
            string address = email is ISemanticText t ? t.Text : AuthApp.Text(email) ?? string.Empty;
            string key = address.Trim().ToLowerInvariant() + "|" + AuthApp.Text(auth.Request.GetValueOrDefault("ip"));
            auth.App.CheckAttempts(key);
            Dictionary<string, object> user = auth.Users.Verify(email, c.Arg(1, "password"), PasswordValue.ProjectAlgorithm(c.Module));
            if (user == null)
            {
                auth.App.Failed(key);
                return null;
            }
            auth.App.Succeeded(key);
            if (!session) return user;
            return auth.LoginPassword(user, c.Bool(2, false) || Values.Truthy(c.Named.GetValueOrDefault("remember")));
        }

        private static object ResetToken(CallContext c)
        {
            AuthApp app = App(c);
            object email = c.Arg(0, "email");
            Dictionary<string, object> record = new UserStore(app).RecordByEmail(email is ISemanticText t ? t.Text : AuthApp.Text(email));
            if (record == null) return null;
            string userId = AuthApp.Text(record["id"]);
            UserStore.Forget(app.Resets, userId);
            string token = AuthApp.NewSecret();
            app.Resets.Put(AuthApp.KeyOf(token), new Dictionary<string, object>
            {
                ["user_id"] = userId,
                ["created_at"] = AuthApp.Stamp(),
                ["expires"] = AuthApp.Now() + app.Settings.ResetLifetime,
            });
            app.Wrote();
            return token;
        }

        private static object ResetPassword(CallContext c)
        {
            AuthApp app = App(c);
            string token = c.Str(0);
            if (string.IsNullOrEmpty(token) || token.Length > 256) return null;
            string key = AuthApp.KeyOf(token);
            Dictionary<string, object> record = app.Resets.Get(key);
            if (record == null) return null;
            if (!(record.GetValueOrDefault("expires") is double ends && ends > AuthApp.Now()))
            {
                app.Resets.Delete(key);
                return null;
            }
            var users = new UserStore(app);
            string userId = AuthApp.Text(record.GetValueOrDefault("user_id"));
            if (users.Record(userId) == null)
            {
                app.Resets.Delete(key);
                return null;
            }
            // The password is checked before the token is used up, so a weak one can be tried again with the same link.
            Dictionary<string, object> user = users.SetPassword(c, userId, c.Arg(1, "password"));
            app.Resets.Delete(key);
            UserStore.Forget(app.Sessions, userId);
            return user;
        }

        private const string VerifyPurpose = "verify_email";

        /// <summary>The text a verification token signs: the user, when it runs out, and their email as it is now.</summary>
        private static string VerifySigned(string userId, long expires, string email) => userId + "|" + expires.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (email ?? string.Empty).Trim().ToLowerInvariant();

        private static object VerificationToken(CallContext c)
        {
            AuthApp app = App(c);
            string userId = UserStore.IdOf(c.Arg(0, "user"), "@verification_token()");
            Dictionary<string, object> record = new UserStore(app).Record(userId)
                ?? throw c.Error($"There is no user with the id '{userId}'. Verification tokens are for the app's users (@register()).", ErrorTypes.NotFound);
            double seconds = 60 * 60;
            if (c.Has(1, "expires") && c.Arg(1, "expires") != null)
            {
                seconds = Duration.Seconds(c.Arg(1, "expires"), "expires");
                if (seconds <= 0) throw c.Error("expires should be more than 0 seconds, such as 1h or 7d.", ErrorTypes.Argument);
            }
            long expires = (long)Math.Ceiling(AuthApp.Now() + seconds);
            string payload = userId + "." + expires.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string signature = AppSecret.Sign(VerifyPurpose, VerifySigned(userId, expires, AuthApp.Text(record.GetValueOrDefault("email"))));
            return Base64Url(System.Text.Encoding.UTF8.GetBytes(payload)) + "." + signature;
        }

        private static object VerifyEmail(CallContext c)
        {
            string token = c.Str(0);
            if (string.IsNullOrEmpty(token) || token.Length > 512) return null;
            int dot = token.IndexOf('.');
            if (dot <= 0) return null;
            string payload;
            try
            {
                payload = System.Text.Encoding.UTF8.GetString(FromBase64Url(token.Substring(0, dot)));
            }
            catch (FormatException)
            {
                return null;
            }
            int split = payload.LastIndexOf('.');
            if (split <= 0 || !long.TryParse(payload.Substring(split + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long expires)) return null;
            string userId = payload.Substring(0, split);
            if (expires <= AuthApp.Now()) return null;
            AuthApp app = App(c);
            var users = new UserStore(app);
            Dictionary<string, object> record = users.Record(userId);
            if (record == null) return null;
            if (!AppSecret.Verify(VerifyPurpose, VerifySigned(userId, expires, AuthApp.Text(record.GetValueOrDefault("email"))), token.Substring(dot + 1))) return null;
            if (record.GetValueOrDefault("email_verified_at") != null) return users.Show(record);
            object now = app.Users is ModelRecordStore ? AuthApp.Clock() : AuthApp.Stamp();
            return users.Update(c, userId, new Dictionary<string, object>(StringComparer.Ordinal) { ["email_verified_at"] = now });
        }

        private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] FromBase64Url(string text)
        {
            string s = text.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s + new string('=', (4 - s.Length % 4) % 4));
        }

        /// <summary>True when the user has verified their email (@verify_email): the verified middleware's check.</summary>
        public static bool IsVerified(object user) => Values.Unwrap(user) switch
        {
            Dictionary<string, object> map => map.GetValueOrDefault("email_verified_at") != null,
            IKObject obj => obj.TryGetMember("email_verified_at", out object at) && at != null,
            _ => false,
        };

        private static object ApiToken(CallContext c)
        {
            AuthApp app = App(c);
            string userId = UserStore.IdOf(c.Arg(0, "user"), "@api_token()");
            if (new UserStore(app).Record(userId) == null)
                throw c.Error($"There is no user with the id '{userId}'. API tokens are for the app's users (@register()).", ErrorTypes.NotFound);
            string token = "ks_" + AuthApp.NewSecret();
            var record = new Dictionary<string, object>
            {
                ["id"] = AuthApp.KeyOf(token).Substring(0, 12),
                ["user_id"] = userId,
                ["name"] = c.Has(1, "name") ? AuthApp.Text(c.Arg(1, "name")) : "token",
                ["created_at"] = AuthApp.Stamp(),
                ["last_used_at"] = null,
            };
            if (c.Has(2, "expires") && c.Arg(2, "expires") != null)
            {
                double seconds = Duration.Seconds(c.Arg(2, "expires"), "expires");
                if (seconds <= 0) throw c.Error("expires should be more than 0 seconds, such as 12h or 30d.", ErrorTypes.Argument);
                record["expires"] = AuthApp.Now() + seconds;
                record["expires_at"] = AuthApp.Clock().AddSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
            }
            app.Tokens.Put(AuthApp.KeyOf(token), record);
            return token;
        }

        private static List<object> Tokens(AuthApp app, string userId) =>
            app.Tokens.All().Where(kv => AuthApp.Text(kv.Value.GetValueOrDefault("user_id")) == userId)
                .Select(kv => (object)new Dictionary<string, object>
                {
                    ["id"] = kv.Value.GetValueOrDefault("id"),
                    ["name"] = kv.Value.GetValueOrDefault("name"),
                    ["created_at"] = kv.Value.GetValueOrDefault("created_at"),
                    ["last_used_at"] = kv.Value.GetValueOrDefault("last_used_at"),
                    ["expires_at"] = kv.Value.GetValueOrDefault("expires_at"),
                })
                .OrderBy(t => AuthApp.Text(((Dictionary<string, object>)t)["created_at"]), StringComparer.Ordinal)
                .ToList();

        private static bool Revoke(AuthApp app, string tokenOrId, string userId)
        {
            if (string.IsNullOrEmpty(tokenOrId)) return false;
            string key = tokenOrId.StartsWith("ks_", StringComparison.Ordinal)
                ? AuthApp.KeyOf(tokenOrId)
                : app.Tokens.All().Where(kv => AuthApp.Text(kv.Value.GetValueOrDefault("id")) == tokenOrId).Select(kv => kv.Key).FirstOrDefault();
            if (key == null || app.Tokens.Get(key) is not { } record) return false;
            if (userId != null && AuthApp.Text(record.GetValueOrDefault("user_id")) != userId) return false;
            return app.Tokens.Delete(key);
        }
    }
}
