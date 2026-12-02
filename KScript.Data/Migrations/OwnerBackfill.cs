namespace KScript.Data.Migrations
{
    /// <summary>
    /// Before 0.35 an Ownable model kept its owner as text in owner ('user:12' or 'guest:&lt;uuid&gt;'). Now it has a
    /// user and a guest relation. db diff sees owner go and user_id/guest_id come, and writes a Run block that copies
    /// each row's owner across before owner is dropped, and one that puts it back for rollback.
    /// </summary>
    internal static class OwnerBackfill
    {
        public static RunStep For(string table, TableSpec after, List<ColumnSpec> oldOnly, List<ColumnSpec> newOnly, Schema target)
        {
            ColumnSpec owner = oldOnly.FirstOrDefault(c => c.Name == "owner" && c.Kind == ColumnKind.Text);
            ColumnSpec user = newOnly.FirstOrDefault(c => c.Name == "user_id" && c.References != null);
            ColumnSpec guest = newOnly.FirstOrDefault(c => c.Name == "guest_id" && c.References != null);
            string key = after.Columns.FirstOrDefault(c => c.IsKey)?.Name;
            if (owner == null || (user == null && guest == null) || key == null) return null;

            string t = MigrationWriter.Text(table);
            string where = $"@db({t})->where({key}: $row.{key})";
            var up = new List<string>
            {
                "// owner ('user:12' or 'guest:<id>') is now the user and guest fields: copy each row's owner across.",
                $"for row in @db({t})->get() {{",
                "  $owner = $row.owner ?? ''",
            };
            var down = new List<string>
            {
                "// Put each row's owner back as text.",
                $"for row in @db({t})->get() {{",
            };
            ColumnSpec guestKey = guest == null ? null : target.Table(guest.References)?.Columns.FirstOrDefault(c => c.IsKey);
            // Each branch but the last ends with continue, so the next is a plain if (KS6001: no elif after it).
            if (user != null)
            {
                bool more = guestKey != null;
                up.Add($"  if $owner->starts_with('user:') {{");
                up.Add($"    {where}->update(user_id: $owner->replace('user:', ''){ToKey(user)})");
                if (more) up.Add("    continue");
                up.Add("  }");
                down.Add($"  if $row.user_id != null {{");
                down.Add($"    {where}->update(owner: \"user:{{ $row.user_id }}\")");
                if (more) down.Add("    continue");
                down.Add("  }");
            }
            if (guestKey != null)
            {
                TableSpec guests = target.Table(guest.References);
                string g = MigrationWriter.Text(guests.Name);
                string stamps = string.Concat(new[] { "created_at", "updated_at" }.Where(c => guests.Column(c) != null).Select(c => $", {c}: @now()"));
                up.Add($"  if $owner->starts_with('guest:') {{");
                up.Add($"    $guest = $owner->replace('guest:', ''){ToKey(guest)}");
                up.Add($"    if @db({g})->where({guestKey.Name}: $guest)->count() == 0 {{");
                up.Add($"      @db({g})->insert({{ {guestKey.Name}: $guest{stamps} }})");
                up.Add("    }");
                up.Add($"    {where}->update(guest_id: $guest)");
                up.Add("  }");
                down.Add($"  if $row.guest_id != null {{");
                down.Add($"    {where}->update(owner: \"guest:{{ $row.guest_id }}\")");
                down.Add("  }");
            }
            up.Add("}");
            down.Add("}");
            return new RunStep(0, null, null, up) { Table = table, Undo = new RunStep(0, null, null, down) { Table = table } };
        }

        /// <summary>->to_int() when the column points to an int key, as User's is.</summary>
        private static string ToKey(ColumnSpec column) =>
            column.Kind == ColumnKind.Integer ? "->to_int()" : string.Empty;
    }
}
