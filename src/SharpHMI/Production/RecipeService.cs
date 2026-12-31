namespace Mugu.SharpHMI.Production;

/// <summary>草稿、已发布版本和待确认预览使用不同的键空间，编辑阶段不会发起设备请求。</summary>
public sealed class RecipeService
{
    private readonly ProductionSession session;
    private readonly IProductionStore store;
    private readonly DeviceActions actions;
    private readonly RecipeDispatcher dispatcher;
    private readonly Dictionary<string, RecipeDefinition> definitions = [];
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, decimal>, bool>> checks = [];
    private readonly Dictionary<Guid, (RecipePreview Preview, long Identity, DateTimeOffset Created)> tickets = [];
    public IReadOnlyList<string> Definitions => definitions.Keys.ToArray();

    /// <summary>动作计算与点位写入均来自同一个宿主协议栈。</summary>
    internal RecipeService(ProductionSession session, IProductionStore store, DeviceActions actions)
    {
        this.session = session;
        this.store = store;
        this.actions = actions;
        dispatcher = new(session, store, actions);
    }

    /// <summary>定义由宿主预先注册，相同修订号不允许改写字段。</summary>
    public void Register(RecipeDefinition definition, Func<IReadOnlyDictionary<string, decimal>, bool>? check = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definition.Id);
        if (definition.Fields.Length == 0 || definition.Fields.Any(x => x.Minimum > x.Maximum ||
            x.DecimalPlaces is < 0 or > 28 || string.IsNullOrWhiteSpace(x.Id)) ||
            definition.Fields.Select(x => x.Id).Distinct().Count() != definition.Fields.Length)
            throw new ProductionException("配方字段定义冲突。");
        var key = $"{definition.Id}:{definition.Revision}";
        var existing = store.Find<RecipeDefinition>(Collection.RecipeDefinitions, key);
        if (existing == null)
            store.Commit(new Change(Collection.RecipeDefinitions, key, definition, session.Now, definition.Id, 0));
        else if (!existing.Fields.SequenceEqual(definition.Fields) ||
                 existing.AtomicPerStation != definition.AtomicPerStation)
            throw new ProductionException("配方字段已变化，请提升修订号。");
        definitions.Add(definition.Id, definition with { Fields = [.. definition.Fields] });
        if (check != null) checks.Add(definition.Id, check);
    }

    /// <summary>返回新数组，避免视图修改已登记的字段。</summary>
    public RecipeDefinition Definition(string id) => definitions[id] with { Fields = [.. definitions[id].Fields] };

    /// <summary>编辑时取出独立快照，不共享页面缓冲区。</summary>
    public Recipe? Draft(string id)
    {
        session.Require(Role.Operator);
        return store.Find<Recipe>(Collection.RecipeDrafts, id);
    }

    /// <summary>版本列表只包含已发布版本，优先展示最近一次发布。</summary>
    public IReadOnlyList<Recipe> Versions(string id, int limit = 100, int offset = 0)
    {
        session.Require(Role.Viewer);
        return store.Page<Recipe>(Collection.RecipeVersions, limit, offset, id);
    }

    /// <summary>先校验全部字段和跨字段条件，再以原编辑号持久化。</summary>
    public Recipe Save(string id, string name, IReadOnlyDictionary<string, decimal> values, int edit)
    {
        session.Require(Role.Engineer);
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) throw new ProductionException("请填写配方名称。");
        var draft = new Recipe(id, definitions[id].Revision, name.Trim(), 0,
            new(values), session.CurrentUser.Name, session.Now, edit + 1);
        Validate(draft);
        store.Commit(new(Collection.RecipeDrafts, id, draft, session.Now, id, edit),
            session.Log("SaveDraft", $"{id} · {draft.Edit}"));
        return draft;
    }

    /// <summary>只从库中重取指定草稿，版本号冲突时整笔事务失败。</summary>
    public Recipe Publish(string id, int edit)
    {
        session.Require(Role.Engineer);
        var draft = Draft(id);
        if (draft?.Edit != edit) throw new ProductionException("草稿已经变化，请重新载入。");
        Validate(draft);
        var number = (Versions(id, 1).FirstOrDefault()?.Version ?? 0) + 1;
        var version = draft with { Version = number, Time = session.Now, Author = session.CurrentUser.Name };
        store.Commit(new(Collection.RecipeVersions, $"{id}:{number}", version, version.Time, id, 0),
            new(Collection.RecipeDrafts, id, draft with { Edit = edit + 1 }, session.Now, id, edit),
            session.Log("Publish", $"{id} · v{number}"));
        return version;
    }

    /// <summary>回退先创建新的草稿，显式发布后获得新版本号。</summary>
    public Recipe Restore(string id, int version, int edit)
    {
        var source = Published(id, version);
        return Save(id, source.Name, source.Values, edit);
    }

    /// <summary>缺字段、精度和规则校验均在服务层复核。</summary>
    private void Validate(Recipe recipe)
    {
        var definition = definitions[recipe.DefinitionId];
        if (recipe.Revision != definition.Revision || recipe.Values.Count != definition.Fields.Length)
            throw new ProductionException("配方字段数量或修订号不匹配。");
        foreach (var field in definition.Fields)
        {
            if (!recipe.Values.TryGetValue(field.Id, out var value) || value < field.Minimum ||
                value > field.Maximum || decimal.Round(value, field.DecimalPlaces) != value)
                throw new ProductionException($"{field.Label} · {field.Minimum}–{field.Maximum} {field.Unit} · 小数位 {field.DecimalPlaces}");
        }
        if (checks.TryGetValue(recipe.DefinitionId, out var check) && !check(recipe.Values))
            throw new ProductionException("配方未通过项目约束。");
    }

    /// <summary>不能用草稿版本替换已发布的下发目标。</summary>
    private Recipe Published(string id, int version) =>
        store.Find<Recipe>(Collection.RecipeVersions, $"{id}:{version}") ??
        throw new ProductionException("找不到已发布版本。");

    /// <summary>冻结变换结果及请求身份，命令调用方只能回传票据号。</summary>
    public RecipePreview Preview(string id, int version)
    {
        session.Require(Role.Operator);
        var source = Published(id, version);
        Validate(source);
        var definition = definitions[id];
        var changes = definition.Fields.Select(f => new Difference(f, source.Values[f.Id],
            actions.Preview(f.ApplyAction, source.Values[f.Id]))).ToArray();
        if (changes.Select(x => x.Preview.Target).Distinct().Count() != changes.Length)
            throw new ProductionException("配方字段指向同一物理目标。");
        if (definition.AtomicPerStation && changes.Any(x => actions.Commit?.Supports(x.Station) != true))
            throw new ProductionException("目标设备不支持整站切换。");
        dispatcher.CheckPending(changes);
        var preview = new RecipePreview(Guid.NewGuid(), source, session.CurrentUser.Name, Array.AsReadOnly(changes));
        lock (tickets)
        {
            if (tickets.Count >= 64) tickets.Remove(tickets.Keys.First());
            tickets.Add(preview.Id, (preview, session.IdentityVersion, session.Now));
        }
        return preview with { Recipe = source with { Values = new(source.Values) } };
    }

    /// <summary>票据一次有效，重新登录、修改原值或超时都要求再次预览。</summary>
    public Task<IReadOnlyList<TargetResult>> ApplyAsync(Guid id, CancellationToken token = default)
    {
        session.Require(Role.Operator);
        lock (tickets)
        {
            if (!tickets.Remove(id, out var item) || item.Identity != session.IdentityVersion ||
                item.Preview.User != session.CurrentUser.Name || session.Now - item.Created > TimeSpan.FromMinutes(2))
                throw new ProductionException("确认已过期，请重新预览。");
            Validate(item.Preview.Recipe);
            var atomic = definitions[item.Preview.Recipe.DefinitionId].AtomicPerStation;
            return dispatcher.ApplyAsync(item.Preview, item.Identity, atomic, token);
        }
    }

    /// <summary>查看已发送未决请求，重启后仍保留原请求号。</summary>
    public IReadOnlyList<TargetResult> Results(bool pendingOnly = false, int limit = 100)
    {
        session.Require(Role.Viewer);
        return store.Page<TargetResult>(Collection.RecipeTargets, limit, subject: pendingOnly ? "Pending" : null);
    }

    /// <summary>查询上次请求，绝不通过重发来判断成功。</summary>
    public Task<IReadOnlyList<TargetResult>> ReconcileAsync(CancellationToken token = default) =>
        dispatcher.ReconcileAsync(token);

    /// <summary>仅供工程师核对实际值不一致的普通参数，原请求保持历史未知。</summary>
    public void AcceptDifference(string key, TargetPreview observed) => dispatcher.AcceptDifference(key, observed);
}
