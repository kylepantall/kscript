# Types and validation

## Introduction

KScript has built-in types for text that means something, called native types: `email`, `url`, `ip`, `country`, `duration`, `color` and [two dozen more](#more-native-types). A value of one of these types is checked and tidied when it is made, and it keeps working as text. You can also make your own types from them. A refinement type adds rules to one type, such as `type Age with [int] { min: 0; max: 150 }`. A joined type puts other types together, such as `type Admin with [User, Auditable]`. A value that passes a type's rules can be used anywhere that type is expected.

```kscript
type Username with [handle] {
  max: 16
  not: [@admin, @root]
  validate: not $value.name->starts_with('_'), 'A username cannot start with _'
}

fn greet(user: Username) => 'Hi ' + $user.name

echo @greet(@Joan)
try {
  echo @greet(@admin)
} catch err {
  echo $err.message
}
```

The rest of this page covers each native type, the operators they support, values written without quotes, and how to build types of your own from them.

## Text with a meaning of its own

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `email` | An address such as `joan@example.com`. | Spaces are trimmed and the domain is lowercased. | `.local`, `.domain` |
| `handle` | `@` followed by letters, digits, `_`, `.` or `-`, up to 30 of them. | Lowercased. | `.name` (without the `@`) |
| `uuid` | A UUID, versions 1 to 8, plus the nil and max UUIDs. | Lowercased to `8-4-4-4-12`. `urn:uuid:`, braces and 32 hex digits are read too. | `.version`, `.timestamp` |
| `regex` | A regular expression with flags `i`, `m`, `s` and `x`. | | `->test()`, `->match()`, `->match_all()`, `->replace()`, `->split()`, `.pattern`, `.flags` |
| `password` | A secret. It never prints. | | `->hash()`, `->verify()`, `->needs_rehash()`, `->strength()`, `->is_strong()`, `->reveal()` |

A native value is still text, and it compares equal to the same text once tidied. An email compares with its domain lowercased. It keeps the string methods that make sense for it, and the editor only suggests those:

| Type | String methods it keeps |
| --- | --- |
| `email` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `lower`, `upper`, `slice`, `split`, `replace`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `handle` | `contains`, `starts_with`, `ends_with`, `count`, `upper`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `uuid` | `contains`, `starts_with`, `ends_with`, `upper`, `slice`, `split`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `regex` | `contains`, `starts_with`, `ends_with`, `count`, `escape`, `markdown_escape` |
| `url` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `replace`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `domain` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `upper`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `ip` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `cidr` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `mac` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `upper`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `slug` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `upper`, `replace`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `file_path` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `lower`, `upper`, `replace`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `slash_path` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `lower`, `upper`, `replace`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `semver` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `mime` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `hex` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `upper`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `base64` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `jwt` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `json` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `csv` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `phone` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `country` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `currency` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `locale` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `timezone` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `split`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `duration` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `date_format` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `cron` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `color` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `upper`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |
| `iban` | `contains`, `starts_with`, `ends_with`, `index_of`, `count`, `slice`, `matches`, `truncate`, `pad`, `escape`, `url_encode`, `markdown_escape` |

A `port`, `card` or `password` keeps none. The rest, such as `->to_date()` on a uuid, are reported in the editor and fail when the script runs. To use one on the text anyway, call `->to_string()` first: `$id->to_string()->to_date()`.

```kscript
$email: email = ' Joan.Smith@Example.COM '
echo "{ $email } { $email.local } at { $email.domain }"
echo "{ $email == 'Joan.Smith@EXAMPLE.com' }"

$who: handle = @Joan_S
echo "{ $who } { $who.name }"

$id = @uuid()
$key = @uuid(v: 8, name: 'joan@example.com')
echo "{ $id.version } { $key.version } { $key == @uuid(v: 8, name: 'joan@example.com') }"
```

To check whether text is a UUID, use `$text->is_a(uuid)`. Use `$text as uuid` to convert it and report invalid text as an error.

`@uuid()` makes a random version 4 UUID. `@uuid(v: 7)` makes a time-ordered version 7 UUID, the usual choice for database keys because new ones sort after old ones; its `.timestamp` is the time it was made. `@uuid(v: 8)` makes a version 8 UUID that is time-ordered too. With `name:`, it is the same UUID every time for that name, and `namespace:` keeps names from different places apart.

A value of the wrong form fails where it is made, with a `Shape` error that says why:

```text
$email doesn't fit email: 'joan@' isn't an email: there's nothing after the @.
```

The editor reports the same problem at the value as you type (KS5012).

## More native types

These work the same way as `email` and `uuid`: a value is checked and tidied where it is made, the editor checks values written in code (KS5012), and each type has methods of its own. The names are lowercase only, so a script's own `Color` or `Duration` type is never confused with them.

```kscript
$site: url = https://example.com:8443/docs?page=2
echo "{ $site.host } { $site.port } { $site.query.page }"
echo $site->with(query: { page: 3 })
echo $site->without(query, fragment)

$home: ip = 192.168.0.12
echo "{ $home.is_private } { $home in '192.168.0.0/16' }"

$v: semver = 1.4.2
echo "{ $v->satisfies('^1.2.0') } { $v->bump('minor') }"

$uk: country = 'United Kingdom'
echo "{ $uk } { $uk.name } { $uk.currency->format(1234.5) } { $uk.flag }"

$wait: duration = 1h30m
echo "{ $wait.minutes } { $wait + 45m }"

$brand: color = '#ff8800'
echo "{ $brand->lighten(0.5) } { $brand->contrast_ratio(white) }"

$pay: card = '4242 4242 4242 4242'
echo "{ $pay } { $pay.brand }"
```

### Web and network

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `url` | An absolute `http`, `https`, `ftp`, `ws` or `wss` URL. | The scheme and host are lowercased. | `.scheme`, `.host`, `.port`, `.path`, `.query`, `.fragment`, `.origin`, `->with(path, query, fragment)`, `->without(query, fragment)`, `->join(path)` |
| `domain` | A domain name such as `api.example.co.uk`. International names work. | Lowercased, without a trailing dot. | `.tld`, `.labels`, `->is_subdomain_of(domain)`, `->ascii()` |
| `ip` | An IPv4 or IPv6 address. | Written the standard way: `2001:db8::1`. | `.version`, `->in(cidr)`, `.is_private`, `.is_loopback` |
| `cidr` | A block of addresses, such as `10.0.0.0/8`. | Host bits are cleared: `10.1.2.3/8` is `10.0.0.0/8`. | `->contains(ip)`, `.network`, `.prefix`, `.size` |
| `mac` | A network card's MAC address. | Six lowercase pairs with `:`. | |
| `port` | A port number from 1 to 65535. It is a number, not text. | | |

### Identifiers and formats

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `slug` | Lowercase words joined by `-`, for URLs. `@slugify(text)` makes one. | | `.words` |
| `file_path` | Where a file or folder is: `./data/input.txt` from the script's folder, `../shared/rates.json` from the folder above, `~/notes.md` from the home folder. Every command that reads or writes files takes one. See [file paths](#file-paths). | Kept as written. | `.name`, `.stem`, `.extension`, `.folder`, `.segments`, `+ 'name'` |
| `slash_path` | Names joined by `/`: a page, menu or category path such as `/docs/getting-started` or `/My Apps/Notes`. It isn't a file: a file is a `file_path`. See [slash paths](#slash-paths). | It always starts with `/` (`home` is `/home`). Spaces around each name, empty parts (`//`), `.` and a trailing `/` are dropped; `..` goes up one. Case is kept. | `.segments`, `.name`, `.parent`, `.depth`, `.is_root`, `->join(more)`, `->is_within(other)` |
| `semver` | A semantic version such as `1.4.2` or `2.0.0-beta.1`. | A leading `v` is dropped. | `.major`, `.minor`, `.patch`, `.prerelease`, `->compare(other)`, `->satisfies(range)`, `->bump(part)` |
| `mime` | A media type such as `application/json; charset=utf-8`. | The type is lowercased. | `.main_type`, `.subtype`, `.essence`, `.params`, `->is('text/*')` |
| `hex` | Hexadecimal digits, such as a hash. | Lowercased; `0x` is dropped. | `.bytes`, `->to_number()` |
| `base64` | Base64 text, standard or URL-safe. `$text->to_base64()` makes one. | | `->decode()`, `.bytes` |
| `jwt` | A JSON Web Token. Its signature isn't checked, so don't trust its claims for sign-in. | | `.header`, `.claims`, `.expires`, `.is_expired` |
| `json` | Text that holds valid JSON. | | `->convert(from: json)` |
| `csv` | Text that holds valid CSV, such as a ```` ```csv ```` block. It isn't a file. See [CSV](#csv). | | `.headers`, `->cells()` with `row:` or `rows`, `column:` or `columns`, `header?`, `as?`, `->save(path)` |

### People and places

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `phone` | A phone number in E.164: `+` then the country code and number. | Spaces, dots, dashes, brackets and a `(0)` are dropped: `+44 (0)7700 900123` is `+447700900123`. | `.country_code`, `.national`, `->tel()` |
| `country` | An ISO 3166 country. Two-letter and three-letter codes and English names are read. | Two capitals: `GB`. | `.name`, `.alpha3`, `.currency`, `.flag` |
| `currency` | An ISO 4217 currency code. | Capitals: `GBP`. | `.name`, `.symbol`, `.digits`, `->format(amount)` |
| `locale` | A language tag such as `en-GB` or `pt-BR`. | Its usual case: `en_gb` is `en-GB`. | `.language`, `.region`, `.name`, `.native_name`, `->format(value)` |
| `timezone` | An IANA time zone such as `Europe/London`, or `UTC`. | Its usual case. | `->offset(at?)`, `->now()`, `->convert(time)`, `->is_dst(at?)` |

### Time

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `duration` | A length of time: `1h30m`, `90s`, `2d`, years and months such as `5y10mo`, ISO 8601 such as `PT1H30M` or `P1Y2M`, or a number of seconds. | The short form: `90m` is `1h30m`. | `.seconds`, `.minutes`, `.hours`, `.days`, `.ms`, `->iso()`, `->after(time?)`, `->before(time?)`, `->add(other)`, `->subtract(other)` |
| `date_format` | How a date is written: `dd-MM-yyyy`, `d MMMM yyyy` or `HH:mm`. Every letter must mean something, so `YYYY-DD` fails with a hint. See [date formats](#date-formats). | | `.tokens`, `.has_date`, `.has_time`, `.example`, `->format(date)`, `->parse(text)` |
| `cron` | A cron schedule of five fields, or `@daily`, `@hourly` and the like. | Lowercased. | `->next(after?)`, `->next_times(count, after?)` |
| `color` | `#rgb`, `#rrggbb`, `#rrggbbaa`, `rgb(...)` or a CSS colour name. | `#rrggbb`, or `#rrggbbaa` with transparency. | `->rgb()`, `->hex()`, `->css()`, `->mix(other, amount?)`, `->lighten(amount?)`, `->darken(amount?)`, `.luminance`, `->contrast_ratio(other)` |

### Money

| Type | What it holds | Tidied | Methods |
| --- | --- | --- | --- |
| `iban` | A bank account number, checked with its mod-97 digits. | Capitals without spaces. | `.country`, `->formatted()`, `.bban` |
| `card` | A payment card number, checked with the Luhn digit. Like a password, it prints masked: `•••• 4242`, in logs and JSON too. | Spaces and dashes are dropped. | `.last4`, `.brand`, `->reveal()` |
| `money` | An amount in a currency: `GBP 9.50`, `9.50 GBP`, `£9.50`, `$12` (USD), `€3.50`, `¥1200` (JPY). The decimal point is always `.`. | The code, a space and the currency's decimal places: `£9.5` is `GBP 9.50`. | `.amount`, `.currency`, `->format(locale?)`, `->add(other, rate?)`, `->subtract(other, rate?)`, `->split(parts)`, `->allocate(ratios)` |

A compact amount such as `GBP1.0` is a money literal. Use an uppercase ISO currency code followed immediately by an amount. It works in assignments, lists and function arguments. For a negative amount, write `-GBP1.0`. An explicitly typed variable also accepts text such as `$price: money = 'GBP 1.00'`.

Addition returns the left amount's currency. To add euros to pounds, supply the number of pounds per euro. You can set the rate once for the running host.

```kscript
@set_exchange_rate(from: 'EUR', to: 'GBP', rate: 0.80)
$price = GBP1.00
$extra = EUR0.75
echo $price + $extra                  // GBP 1.60
echo $price->add($extra, rate: 0.92)  // GBP 1.69
```

To share rates across fresh runs, put them under `money.exchange_rates` in the `config` section of `kscript.json`. The outer key names the incoming currency and the inner key names the receiving currency.

```json
{
  "config": {
    "money": { "exchange_rates": { "EUR": { "GBP": 0.80 } } }
  }
}
```

You can also attach a quote to a particular balance with `$price: money(rates: { EUR: 0.85 }) = GBP1.00`. For each addition, KScript uses the first available rate in this order.

1. An explicit `rate:` in `->add()`, for one call.
2. The receiving value's `money(rates: ...)` table.
3. A rate registered with `@set_exchange_rate()` for this run.
4. The project's `$config.money.exchange_rates` setting.

`+`, `+=`, `->add()`, `->subtract()` and `money[]->total()` use the same rule. A list accumulates in its first amount's currency. Each incoming amount rounds to the receiving currency's smallest unit before addition, with ties rounded away from zero. A missing direction raises `Type`, even when the reverse or an indirect pair exists. Subtraction, comparison and division between two money amounts still require the same currency.

### Arguments for the newer types

| Type | Arguments |
| --- | --- |
| `url` | `schemes` (the schemes allowed, such as `['https']`), `hosts` (the hosts allowed) |
| `ip` | `version` (4 or 6) |
| `hex` | `bytes` (how many bytes it must hold) |
| `phone` | `countries` (the calling codes allowed, such as `['+44', '+353']`) |
| `money` | `rates` (a map from incoming ISO currency codes to positive numeric rates for incoming additions) |

```kscript
$api: url(schemes: ['https'], hosts: ['api.example.com']) = https://api.example.com/v1
$office: ip(version: 4) = 10.0.0.1
echo "{ $api } { $office }"
```

## Operators on native types

A native type says which operators work on its values, and only those work. A `duration` adds, subtracts, scales and compares. A `semver` compares by version. An `email` takes none, so `$email + 1` stops with a message that says so. The editor reads the same list, so it knows what `1h + 30m` gives, and warns about `$version * 2` before the script runs.

```kscript
$wait: duration = 1h30m
echo $wait + 15m                // 1h45m
echo $wait * 2                  // 3h
echo $wait / 30m                // 3
echo 90s < 2m                   // true
echo @now() + $wait > @now()    // true

$v: semver = 1.4.2
echo $v < '1.10.0'              // true: versions compare by number, not as text

$price: money = 'GBP 9.50'
echo $price * 3                 // GBP 28.50
echo $price + 'GBP 0.50'        // GBP 10.00

$home: ip = 10.0.0.1
echo $home + 5                  // 10.0.0.6
echo $home in '10.0.0.0/8'      // true
```

Text next to a native value is read as that type, so `$wait + '15m'` and `$v < '1.10.0'` work. Joining text with `+` still joins text: `'Wait ' + $wait`.

| Type | Operators | `<` `>` and sorting | `for` | False when |
| --- | --- | --- | --- | --- |
| `duration` | `duration + duration`, `duration - duration`, `duration * number`, `number * duration`, `duration / number` (a duration), `duration / duration` (a number), `duration % duration`, `date + duration`, `duration + date`, `date - duration`, `-duration`, `date..date step duration` (`step 1mo` gives each month) | by length (`1mo` and `30d` have no order) | | `0s` |
| `money` | `money + money` (mixed currencies need a directed rate), `money - money` (one currency), `money * number`, `number * money`, `money / number` (rounded to the currency's smallest unit), `money / money` (a number), `-money` | by amount, in one currency | | the amount is 0 |
| `ip` | `ip + number`, `ip - number`, `ip - ip` (a number), `ip..ip step number` | by address, IPv4 first | | |
| `cidr` | `ip in cidr`, `cidr in cidr` | by network, then prefix | its addresses (up to 65,536) | |
| `semver` | | by version: `1.0.0-rc.1 < 1.0.0 < 1.10.0`. `==` ignores build metadata. | | |
| `port` | the number operators (a port is a number) | by number | | |
| `email`, `handle`, `uuid`, `url`, `domain`, `mac`, `slug`, `mime`, `hex`, `country`, `currency`, `locale`, `timezone` | | alphabetical | | |
| `password` | | none, and no `==` either: use `->verify()` | | |
| `regex`, `base64`, `jwt`, `json`, `phone`, `cron`, `color`, `iban`, `card` | | none | | |

A type without an order stops `<` and `->sort()` with a message. Sort by a key instead: `$colors->sort(by: .luminance)`. A few types compare by meaning rather than spelling: `json` ignores spacing and key order, `base64` ignores padding, `cron` compares the times it runs (`@daily == '0 0 * * *'`), and `color` compares the colour (`orange == '#ffa500'`).

Ranges of dates step by a duration, and default to a day:

```kscript
$start = '2026-11-23'->to_date()
for day in $start..$start + 5d {
  echo $day->format('ddd')      // Mon to Fri
}
```

### Lists of one native type

A list whose items are all one native type has that type's list methods as well as every list's. `->only()` and `->without()` take a filter the type declares, or a type name, written without quotes:

```kscript
$versions: semver[] = [1.0.0, 1.1.0-rc.1, 1.1.0-beta.2, 1.0.10]
echo $versions->only(releases)               // 1.0.0, 1.0.10
echo $versions->without(release_candidates)  // 1.0.0, 1.1.0-beta.2, 1.0.10
echo $versions->latest()                     // 1.0.10, the highest release
echo $versions->max()                        // 1.1.0-rc.1, prereleases included

$fees: money[] = ['GBP 9.50', 'GBP 0.50']
echo $fees->total()                          // GBP 10.00

$a: semver = 2.0.0
$mixed = [$a, 'hello', 3]
echo $mixed->only(semver)->only(releases)    // 2.0.0
echo $mixed->without(string)                 // 2.0.0, 3
echo 'hello'->is_a(string)                   // true
```

| Type | Filters | List methods |
| --- | --- | --- |
| `semver` | `releases`, `prereleases`, `release_candidates`, `betas`, `alphas` | `->latest()` |
| `money` | | `->total()` |

An explicitly typed empty list keeps its element type. Filtering also keeps the type when every item is removed. For example, `$mixed->only(semver)->only(releases)` returns `[]` when no versions match. On an empty `semver[]`, `->latest()` returns `null`. On an empty `money[]`, `->total()` returns `null` because there is no currency to sum.

A list of a native type can be written without quotes too, as above: `[1.0.0, 1.1.0-rc.1]`.

## Values without quotes

Some values need no quotes, the same way a regex needs none in JavaScript.

- **Durations** are literals anywhere: `30s`, `500ms`, `1h30m`. See [lengths of time](language.md#values-and-methods).
- **Emails, URLs, UUIDs and regexes** are literals anywhere: `joan@example.com`, `https://example.com/docs`, `3f2a8c1e-9b7d-4c2a-8e1f-0a9b8c7d6e5f`, `/^[a-z]+$/i`. The editor checks them as you type. A URL starts with `http://`, `https://`, `ftp://`, `ws://` or `wss://`, so its `//` is never a comment, and it ends at a space, a comma, a bracket or `->`.
- **Slash paths** are literals anywhere when each name is letters, digits, `_`, `-`, `.`, `~` or `%`: `/docs/getting-started`, `/v1/users/12`. A slash path that is also a regex, such as `/blog/` or `/a/i`, is a regex where no type is declared, and a slash path where one is. A path with spaces in its names, such as `/My Apps/Notes`, needs quotes, except as the whole value of a declared `slash_path` (`$menu: slash_path = /My Apps/Notes`). `$name` and `{ expression }` inside one are filled in.
- **File paths** are literals anywhere when they start `./`, `../` or `~/`: `./data/input.txt`, `../shared/rates.json`, `~/notes.md`. Their names follow a slash path's rules, and `$name` and `{ expression }` inside one are filled in: `./days/day{ $n }.txt`. A path that is absolute or has spaces in it is quoted: `'/var/log/app.log'`.
- **Handles** are written as `@joan` only where a handle is expected: a `handle` variable or parameter, a `not:` or `one_of:` list on a handle type, or next to a handle in `==`. Everywhere else, `@joan` still names the function `joan`.
- **Words** need no quotes where the type is read from text. That covers an enum (`$color: Color = red`), a type with a `pattern` (`$size: Size = 1920x1080`), a refinement of text (`$slug: Slug = my-post`) and the native types: `domain = example.com`, `ip = 10.0.0.1`, `cidr = 10.0.0.0/8`, `timezone = Europe/London`, `semver = 1.4.2`, `duration = 1h30m`, `color = red`, `country = GB` and the rest. Method and function arguments of those types work the same way: `$brand->contrast_ratio(white)`, `@allow(10.0.0.0/8)`, `@release(1.4.2-beta.1)`.

Quoted text always works too: `$who: handle = '@joan'`.

```kscript
enum Color { red, green, blue }

fn paint(color: Color, by: handle) => 'Painted ' + $color + ' by ' + $by

$me: handle = @joan
echo @paint(green, @joan)
echo "{ $me == @joan }"
```

### Recognizing a custom literal by its pattern

A visible refinement of `string`, or of a native type written as a word (`domain`, `semver`, `timezone` and the like), can give an unquoted word its type. Declare a `pattern` on the refinement itself. The pattern must match the whole word, with its usual regex flags. A word can join names and numbers with `-`, `+`, `/` or `.`, with no spaces: `$post = my-first-post`, `$host = api.corp.com`, `$v = 1.4.2`. Numbers alone are still arithmetic (`1+2` is 3), and when no type fits the whole word, no part of it is read as a type on its own.

```kscript
type PasskeySessionKey with [string] {
  min: 8
  normalize: $value->trim()
  pattern: /^passkey_[a-zA-Z]+$/
}

$key = passkey_abc
echo $key  // passkey_abc
```

KScript selects the type before running its normalization and validation. If several types match the word, the checker and runtime name all the candidates. Choose one with `$key = passkey_abc as PasskeySessionKey` or a typed assignment such as `$key: PasskeySessionKey = passkey_abc`. The checker also warns when visible types declare identical regexes with the same flags. Recognized names, flags, and enum arguments keep their existing meanings.

Quotes keep text as a string. To check a computed value, write `$key = "passkey_{$kind}" as PasskeySessionKey`. A repeated word reuses its type lookup while the same declarations are visible. A computed cast evaluates its input on every call. For a short repeated string, KScript can reuse a successful conversion governed entirely by static rules. With a custom normalizer or validator, it runs that code again and can reuse a successful regex match on the resulting text.

The same double-quoted expression works on the right of a typed assignment. When a refinement accepts bare text, it reads braces and variable names literally.

## Slash paths

A `slash_path` is a list of names joined by `/`: where a page sits on a site, a menu or category path, a route segment or a key in a tree. It reads like a URL path, but it never touches the disk. A file or folder is a [`file_path`](#file-paths), so the type has its own name.

```kscript
$menu: slash_path = /My Applications/Something
$site: slash_path = /my-website
echo "{ $menu.name } { $menu.parent } { $menu.depth } { $menu.segments }"
echo "{ $site.parent.is_root } { $site->join('blog/../about') }"

$docs = /docs/guides/start
echo "{ $docs->is_within(/docs) } { $docs.parent.name }"

fn open(page: slash_path) => "Opening { $page }"
echo @open(/help/contact)
```

A bare slash path supports interpolation: `$name` and `{ expression }` are worked out, and a name in braces, such as `{id}`, stays as written because it is a route parameter. A value with `/` in it adds more names. Text becomes a slash path wherever one is expected:

```kscript
$id = 42
$section = 'Guides'
echo /people/$id/edit
echo /docs/{ $section->lower() }/start
echo /people/{id}

$note = { path: 'home' }
$where: slash_path = $note.path
echo $where
```

A route's `path:` is a slash path too, so `Get(path: /people/{id})` and `Get(path: "/people/{id}")` are the same route. A route never fills in values: `{id}` there is matched against the URL. The project templates write route paths without quotes.

The value is tidied when it is made: `' / My  Apps // Notes / '` becomes `/My Apps/Notes`, `/docs/./guides/../start` becomes `/docs/start`, and `/blog/` becomes `/blog`. A slash path always starts with `/`, so text without one gets it: `'home'` and `'home/'` are both `/home`, and `/` on its own (or `''`) is the top. Case is kept, so `/Docs` and `/docs` are different paths. `..` can't go above `/`, and `\` isn't a separator, so `'C:\Apps'` fails with the reason.

| Field or method | What it gives |
| --- | --- |
| `.segments` | The names in order: `['My Applications', 'Something']`. `/` has none. |
| `.name` | The last name: `Something`, or `''` for `/`. |
| `.parent` | The path one up, as a `slash_path`: `/My Applications`, then `/`. It is null for `/`. |
| `.depth` | How many names it has: `2`. |
| `.is_root` | True for `/` itself. |
| `->join(more)` | More names on the end, tidied: `/docs->join('guides/../start')` is `/docs/start`. A `/` at the start of `more` is ignored. |
| `->is_within(other)` | True when it is the other path or under it. Names are compared exactly. |

The editor checks slash paths written in code (KS5012), suggests their fields and methods, and colours `/docs/start` as a value.

## File paths

A `file_path` says where a file or folder is. Write it without quotes, starting from where the script is:

- `./data/input.txt` is in the `data` folder next to the script, and `./` on its own is the script's folder.
- `../shared/rates.json` goes up one folder first. Repeat it to go up further: `../../rates.json`.
- `~/notes.md` starts from your home folder.

Every command that reads or writes files takes one, so a script that reads its puzzle input or its settings needs no quotes and no joining:

```kscript
import KScript.IO

$lines = @read_lines(./data/input.txt)
echo $lines->map(.to_number())->sum()

$day = 3
$notes = @read_text(./days/day{ $day }.txt)
$settings = @read_json(../shared/settings.json)
@write_text(./out/report.txt, $notes)
```

As you type a path, the editor lists the files and folders that are there: after `./` it shows what is next to the script, folders first, and picking a folder such as `./data/` shows what is inside it. Names that start with a dot, such as `.env`, show once you type the dot.

Quote a path that is absolute or has spaces in it: `@read_text('/var/log/app.log')`, `@file('C:\Reports\May 2026.pdf')`. Quoted text and text in a variable work wherever a `file_path` is expected, and relative text such as `'data/input.txt'` is read from the script's folder too.

A file path is kept as written, so it prints the way you wrote it. Its fields read its parts without touching the disk:

```kscript
$report = ./reports/may/summary.final.pdf
echo $report.name       // summary.final.pdf
echo $report.stem       // summary.final
echo $report.extension  // pdf
echo $report.folder     // ./reports/may
echo ./reports + 'may/summary.pdf'
```

| Field or operator | What it gives |
| --- | --- |
| `.name` | The last name, extension included: `summary.final.pdf`. |
| `.stem` | The last name without its extension: `summary.final`. |
| `.extension` | What follows the last dot, without the dot: `pdf`, or `''` when there is none. |
| `.folder` | The folder it is in, as a `file_path`: `./reports/may`. It is null for `./` itself. |
| `.segments` | The names as written, starting with `.`, `..` or `~`: `['.', 'reports', 'may', 'summary.final.pdf']`. |
| `+ 'name'` | The path with more names added after a `/`: `./reports + 'may'` is `./reports/may`. |

To find out about the file itself (its size, when it changed, whether it is there), use `@file(./reports/may/summary.pdf)`, `@exists(...)` and `@is_folder(...)`.

## CSV

A `csv` value is text that holds valid CSV: rows of cells split by commas, one row per line. Write it as a ```` ```csv ```` block, or give a variable the `csv` type and quoted text. Either way, a line that doesn't read as CSV (a quote that never closes, say) is an error where it is written, in the editor and when the script runs.

````kscript
const $prices = ```csv
  fruit,price
  apple,3
  plum,5
  ```

$totals: csv = 'month,total'
````

The first line usually names the columns. `.headers` reads them:

```kscript
echo $prices.headers // ['fruit', 'price']: the first line names the columns
```

### Reading cells

`->cells()` reads the cells of the csv. On its own, or with the `rows` flag, it gives every row; with `columns`, every column. `row:` picks one row and `column:` one column. Rows count from 0 (-1 is the last), and a column is named by its header or counted from 0:

```kscript
echo $prices->cells() // [{ fruit: 'apple', price: 3 }, { fruit: 'plum', price: 5 }]: every row
echo $prices->cells(columns) // { fruit: ['apple', 'plum'], price: [3, 5] }: every column, by its header
echo $prices->cells(row: 0).fruit // 'apple': the header line names each row's keys
echo $prices->cells(column: 'price') // [3, 5]: the cells under the price header
echo $prices->cells(row: 1, column: 'price') // 5: where plum's row meets the price column
```

`row:` and `rows` are one choice, and so are `column:` and `columns`: giving both of a pair is an error. One from each pair works together: `->cells(rows, column: 'price')` is every row's price, the same as `->cells(column: 'price')`. A one row and every column can't go together, because a row's cells are already one a column, so `->cells(row: 0, columns)` is an error that says to use `->cells(row: 0)`.

Cells written as numbers come out as numbers, so they add up straight away. Other cells are text, and so are codes such as `007`, whose leading zero would be lost.

The first line is a header unless every cell on it is a number, because then it is data. Puzzle input and readings usually have no header, so every line is a row of numbers. Say `header` or `not header` when the first line could be either:

````kscript
const $readings = ```csv
  387
  942
  945
  ```

echo $readings->cells(column: 0)->sum() // 2274: every line is a number, so there's no header
echo $prices->cells(not header)->count() // 3: the fruit,price line is a row too
````

Cells are split by commas. When a csv has no commas, tabs or semicolons split them instead, and so do spaces between numbers. Rows can hold different numbers of cells:

````kscript
const $numbers = ```csv
  -903 -642 -518 -585 446
  692 853
  ```

echo $numbers->cells(row: 0) // [-903, -642, -518, -585, 446]: spaces split the numbers
echo $numbers->cells(row: -1)->sum() // 1545: the last row, 692 + 853
echo $numbers->cells(column: 2) // [-518]: the third number of each row long enough to have one
echo $numbers->cells(columns) // [[-903, 692], [-642, 853], [-518], [-585], [446]]
````

Without a header, a column skips the rows too short to reach it, so `column: 2` gives the third number of every row that has one, and `columns` gives shorter lists for the later columns. A column no row reaches is an error. Under a header every row has every column, so a short row there is an error.

Give `as:` a type and the result is checked and turned into it. Rows become records of the type, with their cells turned into its field types:

```kscript
type Price {
  fruit: string
  price: int
}

$cheapest = $prices->cells(as: Price)->min(by: fn(row) => $row.price)
echo $cheapest.fruit // 'apple': 3 is the lowest price
```

### It isn't a file

`@read_csv` reads a file, so it takes a `file_path`. Passing it csv text, as in `@read_csv($prices)`, is an error: "The 'path' argument needs a file_path, but this is csv text, not a file." Its quick fix reads the csv itself instead:

```kscript
echo $prices->cells() // the rows, read from the text itself
```

`->save()` writes it to a file, adding `.csv` when the name has no extension, and `@read_csv` reads that file back:

```kscript
$prices->save('prices') // writes prices.csv
```

## Date formats

A `date_format` says how a date is written. It is checked when it is made, so a slip such as `YYYY` (years are `yyyy`) or `DD` (days are `dd`) fails where it is written, not as odd output later. `->format()` on a date and `->to_date()` on text take one, quoted or not:

```kscript
$uk: date_format = dd-MM-yyyy
$day = '2026-11-22T16:30:00'->to_date()
echo "{ $day->format($uk) } { $day->format(yyyy-MM-dd) } { $day->format('d MMMM yyyy, HH:mm') }"
echo "{ '22-11-2026'->to_date(dd-MM-yyyy)->format(dddd) } { $uk.example } { $uk.has_time }"
```

| Letters | Mean |
| --- | --- |
| `d`, `dd`, `ddd`, `dddd` | The day: `7`, `07`, `Sat`, `Saturday` |
| `M`, `MM`, `MMM`, `MMMM` | The month: `3`, `03`, `Mar`, `March` |
| `yy`, `yyyy` | The year: `26`, `2026` |
| `H`, `HH`, `h`, `hh`, `tt` | The hour on a 24-hour clock, on a 12-hour clock, and `AM` or `PM` |
| `m`, `mm`, `s`, `ss`, `fff` | Minutes, seconds and milliseconds |
| `zzz`, `K` | The offset from UTC (`+01:00`) and the time zone (`Z` for UTC) |

Anything else that is a letter goes in quotes, such as `'at' HH:mm`, apart from `T` and `Z`, which stand for themselves in ISO 8601 (`yyyy-MM-ddTHH:mm:ssZ`). Spaces and punctuation are kept as written. A format of one letter is a standard .NET format: `o` is the round-trip ISO 8601 form, and `d` on its own is the short date. A format without quotes can't hold spaces or a `:` when it is an argument; write `'d MMMM yyyy'` and `'HH:mm'` there, or declare it first (`$at: date_format = d MMMM yyyy, HH:mm`).

`.tokens` lists its parts (`['dd', '-', 'MM', '-', 'yyyy']`), `.example` shows Saturday 7 March 2026 at 14:05:09 written that way, and `->parse(text)` reads text written that way. The editor suggests the letters as you type a date format.

## Passwords

A password prints as `********`. That applies to `echo`, logs, JSON and error messages. It can't be compared with `==` either, because that would leak timing. Hash it to store it, and verify the hash at sign-in:

```kscript
$pw: password = 'correct horse battery staple'
echo "Password: { $pw }"

$stored = $pw->hash()
echo "{ $stored->starts_with('$argon2id$') } { $pw->verify($stored) }"

$weak: password = 'password1'
echo "{ $weak->strength(min: 12, symbol).problems }"
echo "{ $weak->is_strong() }"
```

| Method | What it does |
| --- | --- |
| `->hash(algorithm: argon2id)` | A salted hash in PHC format. The default is `argon2id`; `bcrypt` (cost 12) works up to 72 bytes. |
| `->verify(hash)` | True if the password matches the hash, in constant time. Both formats are read. |
| `->needs_rehash(hash)` | True when the hash was made with other settings, so it can be upgraded at the next sign-in. |
| `->strength(...)` | `{ score, label, ok, problems }`. Score 0 to 4 estimates how hard it is to guess. |
| `->is_strong(...)` | True when `strength` finds no problems. |
| `->reveal()` | The text itself, for the rare place that needs it. |

`strength` and `strong` take named rules: `min` (8 by default) and `max` (length), `upper`, `lower`, `digit` and `symbol` (each one needed), `common: false` (allow the most common passwords), `not: [...]` (words it mustn't contain, such as the user's name) and `score` (the lowest score that passes, 3 by default). The same rules can be given to the type, as in `password(min: 12)`, and then a password that breaks them can't be made.

## Arguments where a type is used

A type can take arguments where it is used. They are the same rules a refinement type has, and they last only for that use:

```kscript
$work: email(domains: ['example.com']) = joan@example.com
$id: uuid(v: 4) = 3f2a8c1e-9b7d-4c2a-8e1f-0a9b8c7d6e5f
$pin: password(min: 4, max: 8, common: false) = '1234'
$title: string(min: 1, max: 80) = 'Hello'
echo "{ $work } { $id } { $pin } { $title }"
```

| Type | Arguments |
| --- | --- |
| `uuid` | `v` (a version, or a list of versions) |
| `email` | `domains` (the domains allowed) |
| `password` | `min`, `max`, `upper`, `lower`, `digit`, `symbol`, `common`, `not`, `score`, `algorithm` |
| Any type | `min`, `max`, `pattern`, `one_of`, `not` |

### Project defaults in kscript.json

`"types"` in [kscript.json](projects.md#project-settings-kscriptjson) sets arguments for every use of a built-in type in the project. Arguments written where the type is used win:

```jsonc
{
  "types": {
    "uuid": { "v": 4 },
    "password": { "min": 12, "symbol": true, "algorithm": "argon2id" },
    "email": { "domains": ["example.com"] }
  }
}
```

## Refinement types

A type built on one built-in type, or on another refinement type, adds rules to it. It has no fields: its values are the base type's values that pass the rules.

```kscript
type Age with [int] { min: 0; max: 150 }

type Slug with [string] {
  pattern: /^[a-z0-9]+(-[a-z0-9]+)*$/
  normalize: $value->trim()->lower()
}

type Username with [handle] {
  max: 16
  not: [@admin, @root]
}

$age: Age = 42
$slug: Slug = ' Hello-World '
echo "{ $age } { $slug }"
try {
  $too_old: Age = 200
} catch err {
  echo $err.message
}
```

Write each rule on its own line, or separate rules on one line with a semicolon. A comma after a rule value, such as `min: 8,`, is a syntax error. A `validate` rule accepts a comma between its test and its message.

| Rule | What it checks |
| --- | --- |
| `min`, `max` | A number's value, or the length of text or a list. |
| `pattern` | Text must match. It is a regex literal such as `/^[a-z]+$/i`, or quoted text. |
| `one_of` | The value must be one of these. |
| `not` | The value must not be one of these. |
| `validate: test, 'message'` | Any expression, with the value as `$value`. Several can be given; each one that fails adds its message. |
| `normalize: expression` | Evaluates an expression with the base value in `$value`. If the expression supplies a function, KScript passes the base value to that function. The rules check the returned value. |
| `factory(value) => ...` | What a value of this type is made into: a value of a type made from it. `factory: ...` reads the value as `$value`. See [Factories](#factories-one-type-several-kinds). |
| `value: expression` | What a value reads as wherever it is used, worked out last, once every rule has passed. `$value` is the checked value, and the result can be of another type. See [What a value reads as](#what-a-value-reads-as). |

A value is converted to the base type first, then normalized, then checked against the rules, and last its `value` rule, if it has one, works out what it reads as. One that fails reports every rule it broke. Rules on a field work the same way: `title: string(min: 1)`.

Calling a type makes a value of it, checked the same way: `Age(42)`, `Slug(' Hello-World ')`. Every declared type works like this (`Repo($data)`, `Size('small')`), and its name is always written bare, without `$`.

### Reading what the pattern captured

A type with a `pattern` often needs a part of its own text: the number in `[/3]`, the unit in `12 cm`. Rather than slicing the text, put the part in brackets in the pattern and read it with `.group()` inside the type's methods. Group `1` is the first group to open, `2` the next, and `0` is the whole match:

```kscript
type DivisionEntry with [string] {
  pattern: /^\[\/0*([1-9][0-9]*)\]$/

  /// The display after pressing this button: divided by its number, rounded down.
  fn apply_to(display: int): int => ($display / .group(1)->to_int())->floor()
}

$button = DivisionEntry('[/05]')
echo $button->apply_to(100)  // 20, because group 1 is '5': the 0 before it is outside the brackets
```

A named group, written `(?<name>...)`, is read by its name. It still counts in the numbering, so `.group('amount')` and `.group(1)` below read the same part:

```kscript
type Measure with [string] {
  pattern: /^(?<amount>[0-9]+) *(?<unit>cm|mm|m)$/

  fn amount(): int => .group('amount')->to_int()
  fn unit(): string => .group('unit')
}

$shelf = Measure('120 cm')
echo $shelf->amount() + 30  // 150, because .group('amount') is the text '120', read as a number
echo $shelf->unit()          // cm
echo $shelf->group(1)        // 120: the same group as 'amount', by its number
```

`.group()` reads the value after `normalize` has run, as that is the text the pattern was checked against. Add `raw` to read the text as it was given instead. A group that took no part in the match, or `raw` text that the pattern doesn't match, gives `null`:

```kscript
type Measure with [string] {
  pattern: /^(?<amount>[0-9]+) *(?<unit>cm|mm|m)$/
  normalize: $value->lower()

  fn unit(): string => .group('unit')
  fn unit_as_written(): string => .group('unit', raw)
}

$shelf = Measure('120 CM')
echo $shelf               // 120 cm, because normalize lowered it
echo $shelf->unit()       // cm, read from the normalized text
echo $shelf->unit_as_written()  // CM, read from the text as it was given
```

`.group()` is there on every type that has a `pattern` and methods or a [`value` rule](#what-a-value-reads-as), in its `validate` and `value` rules, and on its values from outside too (`$shelf->group(1)`). A type made from another one reads its own pattern when it has one, else the nearest one it is made from, so each type a [factory](#factories-one-type-several-kinds) makes reads the groups of its own pattern. Asking for a group the pattern hasn't got is a `Value` error that lists the groups it has, and the editor reports it where you write it:

```text
.group(3) is past the last group. Measure's pattern /^(?<amount>[0-9]+) *(?<unit>cm|mm|m)$/ has 2 groups: .group(0) is the whole match, .group(1) to .group(2) the groups, and .group('amount'), .group('unit') by name.
```

In the editor, `.group(` offers the numbers and names the pattern has, and a misspelt name has a quick fix to the closest one.

### What a value reads as

Sometimes the text a type checks isn't the value you want to work with. A microwave button written `x11` means "times 11": the type should check the text, then let the rest of the script use the number. A `value` rule says what a value of the type reads as wherever it is used:

```kscript
type MultiplierEntry with [string] {
  normalize: $value->trim()->lower()
  pattern: /^x(\d+)$/
  value: .group(1)->to_int()
}

$button = MultiplierEntry(' X11 ')
echo $button      // 11, because value: reads group 1 of 'x11' as a number
echo $button + 1  // 12, because $button is the number 11 wherever it is used
```

The steps always run in the same order, and each one has its own job:

1. The value is converted to the base type: here, text.
2. `normalize` cleans it up, and the result is still the base type: `' X11 '` becomes `'x11'`.
3. The rules (`pattern`, `min`, `max`, `one_of`, `not` and `validate`) check that cleaned-up text.
4. `value` works out what the value reads as: `11`. It runs only once every rule has passed, so it can rely on them.

Inside the `value` rule, `$value` is the checked text, and `.group()` reads what the pattern captured. The result can be any type. A function works too, given the checked text:

```kscript
type Shouted with [string] {
  min: 1
  value: fn(text) => "{$text->upper()}!"
}

echo Shouted('hello')  // HELLO!, because the fn is given the checked text 'hello'
```

The type's methods see the value as it reads: in a method, `$value` is the result of the `value` rule. `.group()` still reads the checked text, so a method can use both:

```kscript
type MultiplierEntry with [string] {
  pattern: /^x(\d+)$/
  value: .group(1)->to_int()

  fn apply_to(display: int): int => $display * $value
  fn label(): string => "times {.group(1)}"
}

$button = MultiplierEntry('x3')
echo $button->apply_to(20)  // 60, because $value is the number 3
echo $button->label()       // times 3, read from the checked text 'x3'
echo $button->is_odd()      // true: $button reads as 3, so it has a number's methods
```

A value keeps its type, so passing it to a parameter of the type doesn't check the number as if it were text. A parameter also takes the text itself, and works it out the same way:

```kscript
type MultiplierEntry with [string] {
  pattern: /^x(\d+)$/
  value: .group(1)->to_int()
}

fn add_ten(entry: MultiplierEntry): int => $entry + 10

echo @add_ten(MultiplierEntry('x5'))  // 15, because the value already has the type
echo @add_ten('x6')                    // 16, because 'x6' is checked, then read as 6
```

A type made from one with a `value` rule reads as the same result, unless it has a `value` rule of its own. Its rules still check the text, so they can use `.group()` too:

```kscript
type MultiplierEntry with [string] {
  pattern: /^x(\d+)$/
  value: .group(1)->to_int()
}

type BigMultiplier with [MultiplierEntry] {
  validate: .group(1)->to_int() > 10, 'must be over 10'
}

echo BigMultiplier('x12') * 2  // 24, because BigMultiplier reads as MultiplierEntry's number
```

A type has at most one `value` rule, and only a type made from one other type has one: a type with fields already reads as its record. A database column of such a type stores the checked text and works the result out again when the row is read.

In the editor, `->` on a value of the type offers the result's methods (a number's, here) along with the type's own, and a text method on it is reported, as it would fail when run.

### Checked conversions with `as`

Use `expression as Type` when you need a typed value inside an expression. KScript evaluates the expression once, then applies the same conversion, normalization and validation as a typed assignment. A failed check raises an error at the cast.

```kscript
type PasskeySessionKey with [string] {
  min: 8
  normalize: fn(c) => $c->trim()
  pattern: /^passkey_[a-zA-Z]+$/
  fn length() {
    return $value->count()
  }
}

fn key_length(key: PasskeySessionKey) => $key->count()

$kind = 'login'
$session_key = "passkey_{$kind}" as PasskeySessionKey
echo $session_key  // passkey_login
echo $session_key->count()  // 13
echo $session_key->length()  // 13
echo @key_length($session_key)  // 13
```

The opening slash comes before the `^` anchor in a regex literal. Here the normalizer receives the string before the pattern runs. You can also write `normalize: $value->trim()` directly.

`as set` and `as list` move between a list and a [set](methods/set.md). A set keeps each item once, so `['tea', 'milk', 'tea'] as set` holds two items, and `$set as list` gives them back as a list in the order they were added:

```kscript
$drinks = ['tea', 'milk', 'tea'] as set
echo $drinks->count()          // 2
echo ($drinks as list)->type() // string[]
```

A helper can live on the type itself. The normalizer can call it with `@trim_key($value)` or pass the function as `normalize: @trim_key`. Both forms use the input string. KScript finds helpers declared later in the block, inherited methods, and functions declared in the surrounding module. A method on the type takes precedence over a module function of the same name.

```kscript
type KeyText with [string] {
  normalize: @trim_key($value)
  fn trim_key(key: string) => $key->trim()
}
echo KeyText('  passkey_Login  ')  // passkey_Login
```

A `PasskeySessionKey` supports the methods of `string` and its own methods. Inside a refinement method, `$value` is the underlying value and `$this` is the refined receiver, so `$this->length()` can call another method on the type. A refinement inherits methods from its base and can replace one by declaring the same name. Use `$value` to call the underlying built-in method. You can also pass the key to a typed function such as `key_length`. In a record method, `$this.field` reads a field of the record.

The target can also be a built-in type (`$text as int`), a type with local rules (`$name as string(min: 2)`), or a list (`$rows as Repo[]`). An optional target such as `PasskeySessionKey?` accepts null and validates every non-null value. Parenthesize an arithmetic expression to convert its result, as in `($a + $b) as int`.

Converting one number with `as int`, a typed variable (`$n: int = 3.9`) or an `int` parameter drops the fraction and gives `3`. Data checked against a type is stricter: an `int` field, an `int[]` item or a refinement of `int` reports a number that isn't whole (`needs a whole number, but got a number (12.9)`) instead of cutting it down. Text such as `'NaN'` or `'Infinity'` is not a number, and a plain number such as `'1.5'` is not a date.

### Your own native types

`kscript make native` writes a refinement type to `natives/` that works like a built-in one. Every script in the project can use it without an import, the same way the `extensions/` folder works. Values of it are written without quotes where the type reads text, they are checked wherever the type is used (assignments, arguments, a call of the type and request bodies), and the editor checks the values written in code:

```sh
kscript make native Sku --pattern '/^[A-Z]{3}-\d{4}$/' --normalize '$value->trim()->upper()'   # text in a pattern, tidied first
kscript make native Percent --base int --min 0 --max 100   # a whole number from 0 to 100
kscript make native Username --base handle --max 16 --not @admin,@root   # a handle, with names that aren't allowed
kscript make native CompanySite --base url --validate '$value.host->ends_with("example.com"), "Use a company site"'   # a URL with a rule of its own
kscript make native Multiplier --pattern '/^x(\d+)$/' --value '.group(1)->to_int()'   # text such as x11 that reads as the number 11
```

The first one writes `natives/sku.kscript`:

```kscript
/// Sku: a native type built on string. A value that breaks a rule fails where it is made, and the editor checks the values written in code.
type Sku with [string] {
  normalize: $value->trim()->upper()
  pattern: /^[A-Z]{3}-\d{4}$/
  // Rules: normalize, pattern, min, max, one_of, not, validate and value. Add methods with fn.
}
```

Then, in any script in the project:

```kscript
$sku: Sku = abc-1234   // ABC-1234
fn price(of: Sku) => 10
```

`--base` selects the base type, which defaults to `string`. It accepts native types such as `url`, `domain` and `country`, or another refinement. The rules are `--pattern`, `--min`, `--max`, `--one-of a,b`, `--not a,b`, `--normalize`, `--validate "test, 'message'"` and `--value`, which says what a value reads as (see [What a value reads as](#what-a-value-reads-as)). Declare methods with `fn` in the type body and call them with `->`.

The block holds only the rules and the `fn` methods, never statements. Code such as `echo` or `if` goes inside a method, and the editor reports it as an error anywhere else in the block, saying what the block holds:

```kscript
type Percent with [int] {
  min: 0
  max: 100

  // A method: code goes in here. echo or if on its own line in the block is an error.
  fn is_full() => $value == 100
}
```

The same goes for every declaration's block: a record type holds its fields, rules, `construct` and methods; a model its fields, `validate:` rules and methods; a job its fields and its `handle`, `failed` and `middleware` functions; an error its fields; an `extend` block its methods; and an enum its values. Completion in a block suggests only what it can hold. In an XML project, the file is a `<type>` element in `natives/sku.ks.xml`.

The types and enums in every file under `natives/` (subfolders too) are the project's own native types. `"natives"` in [kscript.json](projects.md#project-settings-kscriptjson) names other folders or globs, and `kscript make native` writes to the first folder it lists:

```json
{ "natives": ["src/types", "shared/**/*.kscript"] }
```

A type a script declares itself wins over a project type of the same name.

### Factories: one type, several kinds

Sometimes one kind of value comes in several shapes, and each shape needs its own rule and its own behaviour. A microwave's keypad has digit buttons (`7`), multiplier buttons (`[*2]`) and a backspace (`<`). They are all buttons, but each one is read differently and does something different when pressed.

Give the parent type a `factory`. It says what a value of the type is made into, and it gives back a value of a type made from the parent with `with [Parent]`. Each of those types keeps its own rule. The usual factory is a `try each`, which tries each type in turn:

```kscript
type MicrowaveButton with [string] {
  validate: not $value->contains(' '), 'a label has no spaces'
  factory(label) => try each $label |> NumberEntry, MultiplierEntry, BackspaceEntry

  fn apply(total: int): int => $total
}

type NumberEntry with [MicrowaveButton] {
  pattern: /^[0-9]+$/
  fn apply(total: int): int => $total * 10 ** $value->count() + $value->to_int()
}

type MultiplierEntry with [MicrowaveButton] {
  pattern: /^\[\*([0-9]+)\]$/
  fn apply(total: int): int => $total * .group(1)->to_int()
}

type BackspaceEntry with [MicrowaveButton] {
  one_of: ['<']
  fn apply(total: int): int => $total ~/ 10
}
```

Calling the parent reads a label and gives back what the factory made of it. Each value keeps its own type, and its text is still the label:

```kscript
$button = MicrowaveButton('[*11]')
echo $button                           // [*11]
echo $button->is_a(MultiplierEntry)    // true, because [*11] matches MultiplierEntry's pattern
echo $button->is_a(MicrowaveButton)    // true, because a MultiplierEntry is still a MicrowaveButton
echo MicrowaveButton('7')->is_a(NumberEntry)  // true
```

`factory(label) => ...` names the value. `factory: ...` is the same factory with the value as `$value`, as `validate:` and `normalize:` read it:

```kscript
type Reply with [string] {
  factory: try each $value |> ShortReply, AnyReply
}

type ShortReply with [Reply] {
  max: 3
}

type AnyReply with [Reply] {
  min: 1
}

echo Reply('ok')->is_a(ShortReply)     // true, because ShortReply is tried first
echo Reply('hello')->is_a(AnyReply)    // true, because hello is too long for ShortReply
```

#### Why a factory

Because each value keeps its own type, code that takes a `MicrowaveButton` never needs to ask which kind it has: calling a method runs the type's own version, or the parent's when the type doesn't declare one.

```kscript
type MicrowaveButton with [string] {
  factory(label) => try each $label |> NumberEntry, MultiplierEntry, BackspaceEntry
  fn apply(total: int): int => $total
}

type NumberEntry with [MicrowaveButton] {
  pattern: /^[0-9]+$/
  fn apply(total: int): int => $total * 10 ** $value->count() + $value->to_int()
}

type MultiplierEntry with [MicrowaveButton] {
  pattern: /^\[\*([0-9]+)\]$/
  fn apply(total: int): int => $total * .group(1)->to_int()
}

type BackspaceEntry with [MicrowaveButton] {
  one_of: ['<']
  fn apply(total: int): int => $total ~/ 10
}

fn parse_buttons(input: string): MicrowaveButton[] =>
  $input->split(' ')->map(fn(label) => MicrowaveButton($label))

fn calculate(buttons: MicrowaveButton[]): int =>
  $buttons->reduce(fn(total, button) => $button->apply($total), 0)

$buttons = @parse_buttons('1 2 [*3] <')
echo @calculate($buttons)  // 3: 1, then 12, then 36, then the backspace drops the 6
echo MicrowaveButton('[*3]')->apply(12)  // 36, because MultiplierEntry's apply multiplies
echo MicrowaveButton('<')->apply(36)     // 3, because BackspaceEntry's apply drops the last digit
```

The typed list `MicrowaveButton[]` and the `button` in `reduce` keep each item's type, so `[*3]` is still a `MultiplierEntry` inside `calculate`, and its own `apply` is the one that runs.

#### How a value is made

When you call `MicrowaveButton($label)`, KScript:

1. checks the parent's own rules once (here, no spaces),
2. runs the factory with the label, and
3. gives back what the factory made, which must be a value of `MicrowaveButton` or of a type made from it.

With `try each`, the order written is the order tried, so put the more specific type first: a reply of `ok` fits both `ShortReply` and `AnyReply`, and `ShortReply` wins because it comes first. The types the factory makes don't check the parent's rules a second time. A type's `validate` rules run once its plain rules (`pattern`, `min`, `max`, `one_of`, `not`) pass, so a rule may rely on the pattern having matched.

#### When nothing fits

A label that fails the parent's own rules gets that error, and the factory doesn't run. A label no type in the `try each` fits gets one `Shape` error naming the parent, the label and every type tried:

```kscript
try {
  $button = MicrowaveButton('[x]')
} catch Shape as err {
  echo $err.message
  // The value doesn't fit MicrowaveButton: the string '[x]' fits none of NumberEntry, MultiplierEntry, BackspaceEntry.
}
```

To say it in your own words, end the `try each` with a `_ =>` line that throws:

```kscript
type Coin with [string] {
  factory(side) => try each $side |>
    Heads,
    Tails,
    _ => throw Validation "A coin lands on heads or tails, not {$side}"
}

type Heads with [Coin] {
  one_of: [heads]
}

type Tails with [Coin] {
  one_of: [tails]
}

echo Coin('heads')->is_a(Heads)  // true
```

A rule that fails only means "not this type", so the next one is tried. An error a rule throws, such as a division by zero inside `validate`, is not a mismatch: it goes on up to the caller.

#### Making a type directly

You may also call a type the factory makes. `MultiplierEntry('[*3]')` checks the parent's rules and then `MultiplierEntry`'s, and nothing else: the factory doesn't run, so `MultiplierEntry('12')` is a `Shape` error even though `12` is a fine `NumberEntry`.

#### Types in separate files

Each type may live in its own file. Put the parent and the types made from it in the project's `natives/` folder: every script sees them without an import, so the parent may come before or after them. The project's `kscript check` and the editor check the factory the same way:

- each type the `try each` names must be made from the parent (`with [MicrowaveButton]`),
- the factory never calls the parent itself, which would run the factory again, forever,
- `factory(label) => ...` takes the one value, and
- the factory goes on a type made from one other type, not on a type with fields.

In the editor, the `factory` line is offered in a type made from one other type, the `|>` and each comma after it offer the types made from the parent that the factory doesn't try yet, and each name goes to its type. The `variants: [...]` list that came before `factory` is an error that says what to write instead.

### Neighbours: the values beside it in a list

A value read from a sequence sometimes needs to know what came before or after it. A backspace takes back the button pressed just before it; a closing bracket belongs to the opening one ahead of it. Inside a type's own methods, `.behind` is the value before this one in its list and `.ahead` is the value after it:

```kscript
type Key with [string] {
  factory(label) => try each $label |> Digit, Backspace

  /// What the key shows on its label.
  fn label(): string => $value
}

type Digit with [Key] {
  pattern: /^[0-9]$/

  /// True when the next key is a backspace, which takes this digit back.
  fn undone(): bool => .ahead != null and .ahead->is_a(Backspace)
}

type Backspace with [Key] {
  one_of: ['<']

  /// The key this backspace takes back: the one pressed just before it.
  fn undoes(): Key? => .behind
}

$keys = '4 2 <'->split(' ') as Key[]
$back = $keys[2] as Backspace
echo $back->undoes()                  // 2, because .behind is the key pressed before the backspace
echo ($keys[1] as Digit)->undone()    // true, because the key after the 2 is a backspace
echo ($keys[0] as Digit)->undone()    // false, because the key after the 4 is a 2
```

A value learns its place when its list is typed: `as Key[]` as above, a `Key[]` variable, parameter, field or return type. Each value keeps the place it had in that list then, so a value you filter out of the list, or pass on as a `Backspace`, still knows the keys that were beside it:

```kscript
type Key with [string] {
  factory(label) => try each $label |> Digit, Backspace
  fn label(): string => $value
}

type Digit with [Key] {
  pattern: /^[0-9]$/
}

type Backspace with [Key] {
  one_of: ['<']
  fn undoes(): Key? => .behind
}

fn parse_keys(input: string): Key[] =>
  $input->split(' ')->map(fn(label) => Key($label))

$keys = @parse_keys('7 3 <')
$backspaces = $keys->filter(fn(key) => $key->is_a(Backspace))
echo ($backspaces[0] as Backspace)->undoes()  // 3, its neighbour in the list parse_keys returned
```

The rules:

- **Typed as the top type, or null.** `.ahead` and `.behind` are typed as the type at the top of the `with` chain with `?` (here `Key?`), because the first value has nothing behind it and the last has nothing ahead. Each neighbour keeps its own type, so `->is_a(Digit)` tells you which kind it is. Calling a method on one without `?.` or a `!= null` check is a warning in the editor, as for any value that may be null.
- **Neighbours know their neighbours.** `.behind?.behind` is two values back.
- **Only inside the type's own methods.** That is where a value always knows its list. `$keys[1].ahead` outside the type, `.ahead` in a `for` loop, or `$key.ahead` in another type's method is an error, in the editor and in the run:

```text
.ahead is read inside Key's own methods, such as fn next(): Key? => .ahead, where a value knows the list it was read into.
```

- **A value made on its own has no neighbours.** `Backspace('<')->undoes()` has no list, so reading `.behind` in it is a `Value` error. The editor reports it on the call when it can see the value was made on its own:

```text
->undoes() reads .behind, but this Backspace was made on its own, not read into a typed list, so it has no neighbours. A value knows its neighbours when its list is typed, such as $labels as Key[], or a Key[] parameter, field or variable.
```

- **You only pay for what you read.** A list keeps its values' places only when one of their types' methods reads `.ahead` or `.behind`. A type that never reads them is as fast as before and carries nothing extra.

In the editor, `.` inside a method offers `ahead` and `behind` (and again after `.behind?.`), with the type they read as, and hovering them says what they are. They are never offered where they would be an error.

### Native types from packages

A package adds a native type with `p.NativeType(new IsbnType())`, where `IsbnType` is a subclass of `NativeType` (KScript.Core). The base class makes a type say everything the language does with its values, so none can be left out: its name, description and example, how text becomes a value (`Parse`), how it is written without quotes, what `==` means (`Equality`), whether `<` and sorting work (`Ordering`), whether a `for` loop can walk it (`Iteration`), its operators (`DeclareOperators`), its fields and methods (`DeclareMembers`), the filters and methods of a list of it (`DeclareListMembers`), the string methods it keeps and the values the editor offers. "None" is a fine answer to any of them, written as an empty body or `Ordering.None`. `DurationType` is the one to copy. Once the package is imported, the type works like a built-in one: values without quotes, checks in the editor, `->type()` and OpenAPI schemas. Native type names are lowercase, and a name that is taken can't be reused.

## Joined types

A type built on other types with fields has all of their fields, rules and methods, merged left to right. Fields it declares itself win. A value of the joined type fits wherever one of its bases is expected:

```kscript
type User {
  name: string
  email: email
}
type Auditable {
  created: date
  validate: $created <= @now(), 'created is in the future'
}
type Admin with [User, Auditable] {
  level: int = 1
}

fn welcome(user: User) => 'Welcome ' + $user.name

$admin = Admin({ name: 'Joan', email: 'joan@example.com', created: '2026-01-05' })
echo "{ @welcome($admin) } { User->is($admin) } { $admin.level }"
```

When two bases have a field with the same name but different types, the joined type must declare that field itself. The same goes for a method two bases both have: declare it in the joined type to choose. In the editor, the lightbulb on a joined type offers to override each method it gets from its bases, and writes the stub. `User->is($admin)` says whether a value is a User, and `User->is(Admin)` whether a type is built on User. A `validate:` rule in a type with fields sees the fields as `$name`, `$email` and so on.

## Constructors

A type with fields takes any of them when a value is made. A `construct` block narrows that: it lists what a caller may pass, and every other field becomes the value's own state.

```kscript
import KScript.Math

type Point {
  construct({
    x: number,
    y: number = 0,
  }) {
    .length = (.x * .x + .y * .y)->sqrt()
  }

  length: number
}

$point = Point(x: 3, y: 4)
echo "{$point.x}, {$point.y} is {$point.length} from the origin"
```

- The fields in the braces are written like any other field, separated by commas. A short list fits on one line: `construct({ name: string })`.
- The block after them is optional. It runs once each time a value is made, after the passed fields are checked, and can set any field of the type.
- A field outside `construct` starts with its default. Without one it starts empty: `0`, `''`, `false`, `[]`, `{ }` or null.
- Passing a field that `construct` doesn't list is an error that names the fields it takes. The editor reports it as you type.
- A joined type runs its bases' `construct` blocks first, then its own.

An input whose type is a [model](data.md) can default to the record the route holds. `@inject()` reads the model from the input's type and takes the route parameter with the input's name:

```kscript
type PostSummary {
  construct({ post: Post = @inject() }) {
    .words = .post.body->split(' ')->count()
  }

  words: int
}

// a controller on /posts/{post}
fn stats() => PostSummary()
```

`@inject(can: read)` asks the model's [policy](auth.md#policies) as the record is taken: `construct({ post: Post = @inject(can: read) })`.

`PostSummary(post: $other)` still takes what it is given. Where no route is being answered, leaving the input out is an error that names it. See [taking the route's record](components.md#take-the-routes-record-with-inject) for the rules.

A [component](components.md#inputs-and-state-with-construct) uses the same block to separate the attributes a page may set from the state it keeps.

## Private fields and methods

Put `private` in front of a field or a method to keep it to the type. Only the type's own methods, its `construct` block and (for a component) its `render` can use it.

```kscript
type Counter {
  construct({ start: int = 0 }) {
    .count = .start
  }

  private count: int

  private fn doubled() => .count * 2

  fn total() => $this->doubled() + .count
}

$counter = Counter(start: 2)
echo $counter->total()
```

- Code outside the type can't read a private field (`$counter.count`), set it, pass it when a value is made, or call a private method (`$counter->doubled()`). `kscript check` reports each, and the same error stops a running script.
- A private field is left out when a value is shown or turned into JSON, so `$counter->convert(to: json)` is `{"start":2}`.
- A method reaches the private members of another value of its own type, such as `fn same(other: Counter) => $other.count == $count`.
- A [joined type](#joined-types) uses the private members of the types it is built on.
- The editor offers private members only inside the type.
- On a [model](data.md) a private field is still a column. It is stored and loaded as usual, and only the model's own methods read it.
- There is no `public`, because it is what every other member already is.

`private` is about what other code may use. It isn't secrecy: the state of a [live component](components.md) travels to the browser and back, signed, whether it is private or not.

## Types read from text

A type with fields and a `pattern` can be made from text. The pattern's named groups fill the fields of the same name, and each one is converted to its field's type. `fn` inside a type adds a method, which sees the fields:

```kscript
import KScript.Math

enum Unit { cm, in, mm }

/// A size such as H4cmW12in: height 4 cm, width 12 inches.
type Dimensions {
  pattern: /^H(?<height>[\d.]+)(?<height_unit>cm|in|mm)W(?<width>[\d.]+)(?<width_unit>cm|in|mm)$/i
  height: number
  height_unit: Unit
  width: number
  width_unit: Unit
  fn width_in(unit: Unit) => @convert_length(.width, .width_unit, $unit)
}

$size: Dimensions = H4cmW12in
echo "{ $size.width } { $size.width_unit } is { $size->width_in(cm) } cm"
```

When the text needs more than a pattern, `parse:` gives an expression that returns a map of the fields. It sees the text as `$value` and, with a pattern, the match as `$match`.

## Regular expressions

A regex literal is written between slashes, with its flags after them. Named groups come back by name:

```kscript
$date = /(?<year>\d{4})-(?<month>\d\d)/
$found = $date->match('Due 2026-11')
echo "{ $found.groups.year } { $date->test('no date') }"
echo "{ $date->replace('2026-11', '${month}/${year}') }"
echo "{ /\s*,\s*/->split('tea, coffee ,milk') }"
echo "{ /\d+/->match_all('3 cats, 12 dogs')->map(.text) }"
```

`->match()` returns `{ text, index, groups, captures }`, or null when nothing matches. A regex that takes longer than a second to match stops with an error, so a bad pattern can't hang a server. In XML, write `<` inside an attribute or text as `&lt;`.

## Built-in functions that take these types

String methods that work with patterns take a regex literal, with its flags, or text holding a pattern. Either way, a match that takes longer than a second stops with an error:

```kscript
$title = 'Hello  World, hello'
echo "{ $title->matches(/^hello/i) } { $title->find_all(/hello/i) }"
echo "{ $title->replace(/\s+/, ' ') } { 'tea, coffee ,milk'->split(/\s*,\s*/) }"
echo "{ $title->replace(/(?<w>world)/i, '[${w}]') }"
```

`->replace()` and `->split()` still take plain text too, which is matched as it is written. The `list` method of a storage folder takes a wildcard such as `'*.json'` or a regex matched against each name, such as `/^notes\/.*\.md$/`.

In KScript.Terminal, `input` reads the new types: `type="email"`, `handle` or `uuid` asks again with the reason when the answer doesn't fit, and `type="password"` hides what is typed and keeps the answer as a password.

## In XML

In XML, the same types are attributes and elements of `<type>`:

```xml
<type name="Username" with="handle" max="16" not="@admin, @root">
  <validate test="not $value.name->starts_with('_')" message="A username cannot start with _" />
</type>
<type name="Admin" with="User, Auditable">
  <field name="level" type="int" default="1" />
</type>
<let name="who" type="Username" value="@joan" />
<type name="Point">
  <construct>
    <field name="x" type="number" />
    <set name="doubled" value="$x * 2" />
  </construct>
  <field name="doubled" type="number" />
</type>
```

The rules that are code are elements: `<validate test="..." message="..." />`, `<normalize value="..." />` and `<value value=".group(1)->to_int()" />`. A `<construct>` holds the fields a caller may pass, then the statements to run. A private member has `private="yes"` on its `<field>` or `<fn>`. `kscript convert` turns either form into the other.

## Ideas for later

These would work the same way and could be added next: `date_range`, and phone numbers written the national way with a default region. Tell us which you would use first.
