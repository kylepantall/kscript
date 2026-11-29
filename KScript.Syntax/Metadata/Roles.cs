namespace KScript.Metadata
{
    /// <summary>
    /// What a built-in element is to the editor, declared by the package that registers it
    /// (<c>new ElementInfo("job", ...) { Role = ElementRole.Job }</c>). The analyzer reads the role, never the package's
    /// name, so a check follows the element wherever it is registered, and an element of the same name from another
    /// package (a migration's Field, a page's type) isn't mistaken for it.
    /// </summary>
    public enum ElementRole
    {
        None,

        /// <summary>A value that can't change: <c>const</c>.</summary>
        Constant,

        /// <summary>A set of named values: <c>enum</c>.</summary>
        Enum,

        /// <summary>A record type: <c>type</c>.</summary>
        Type,

        /// <summary>A record type whose records are kept in a table: <c>model</c>.</summary>
        Model,

        /// <summary>A record type that listeners hear about: <c>event</c>.</summary>
        Event,

        /// <summary>An error type: <c>error</c>.</summary>
        Error,

        /// <summary>Methods added to a type: <c>extend</c>.</summary>
        Extend,

        /// <summary>One field of a type, an error or a construct: <c>field</c>.</summary>
        Field,

        /// <summary>The clean-up of a refined type's value: <c>normalize</c>.</summary>
        Normalize,

        /// <summary>Work queued for later: <c>job</c>.</summary>
        Job,

        /// <summary>Functions that run when an event is dispatched: <c>listener</c>.</summary>
        Listener,

        /// <summary>Who may do what to a model's records: <c>policy</c>.</summary>
        Policy,

        /// <summary>A body of test code: <c>test</c>, <c>before_each</c>, <c>after_each</c>.</summary>
        Test,

        /// <summary>A block that must fail, which declares the error after it: <c>expect_error</c>.</summary>
        ExpectError,

        /// <summary>A route answered by a controller or the statements inside it: <c>Get</c>, <c>Post</c>, <c>Route</c>...</summary>
        Route,

        /// <summary>The usual routes of a resource, answered by an imported controller's functions: <c>Resource</c>.</summary>
        Resource,

        /// <summary>The other parts of a route file: <c>Routes</c>, <c>Group</c>, <c>Middleware</c>, <c>ModelUpdate</c>.</summary>
        Routing,
    }

    /// <summary>
    /// What a built-in command or method is to the editor, declared where the package registers it
    /// (<c>p.Command("sql", ...).Info.Role = CallableRole.Sql</c>), so the analyzer's checks for it don't name packages.
    /// </summary>
    public enum CallableRole
    {
        None,

        /// <summary>Runs SQL text whose <c>{ }</c> values are parameters: <c>@sql()</c>.</summary>
        Sql,

        /// <summary>A query on a table named by its first argument: <c>@db('posts')</c>.</summary>
        Table,

        /// <summary>A method on a model, a query or a record: its column arguments are the model's fields, and a query chain sends SQL.</summary>
        Records,

        /// <summary>Gives a controller the record a route names: <c>@inject()</c>.</summary>
        Inject,

        /// <summary>Asks a model's policy about an ability: <c>@can(update, $post)</c>.</summary>
        Ability,

        /// <summary>The URL of a named route, whose first argument is a route name: <c>@route('people.show', 7)</c>.</summary>
        RouteUrl,
    }
}
