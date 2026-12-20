# 猫头鹰仓库（Owlstorage）

背包没有所需通货时，Owlstorage 会改用个人仓库中的通货，对最近的保险箱、精华或瓦尔支线区域入口使用。这些
是可以使用通货更改词缀的场景对象。目标仍按原有规则处理该通货：效果、掷骰、限制与成功后才扣费完全不变。

## 使用方法

进入区域时，Owlstorage 会把含有可堆叠通货的个人仓库页内容同步给客户端，因此即使背包里没有对应通货，保险箱、
精华或瓦尔支线区域入口上的**原生快捷通货按钮**也会显示仓库中的通货。点击按钮即可按原有规则使用，并优先扣
背包，再从个人仓库扣款。

也可以站在保险箱、精华或瓦尔支线区域入口的正常交互范围内，输入：

```
/owlstorage <通货>
```

例如 `/owlstorage Chaos Orb` 或 `/owlstorage Vaal Orb`。先匹配完整英文物品名；物品名中无歧义的一部分也可以。

- 通货在主背包或扩展背包中时，优先使用背包里的那一叠；否则从个人仓库扣 1 枚：先查通货仓库页，再查其他
  可见的个人仓库页。跳过交易与文件夹仓库页；公开仓库页如果存有选中的那一叠，也可以使用。
- 仓库里没有对应通货，或目标按原有规则拒绝该通货时，不会消耗任何物品。
- 只尝试正常交互范围内最近的保险箱、精华或瓦尔支线区域入口。瓦尔支线区域入口仍需要原有的地图条件
  （清醒梦境）和地图所有权。
- 通货效果与目标结果由 LocalExile 现有的世界物件通货流程处理；Owlstorage 只增加仓库作为支付来源。

Owlstorage 是纯服务端 mod，不需要 LECE 客户端插件。

## 兼容性

Owlstorage 需要 LocalExile 的 `WorldObjectCurrencySources` 钩子，目前尚未包含在任何发布版中。清单暂时列的是
最新发布版（`0.9.1-beta`）；需要包含该钩子的发布版才能运行。

## 构建

```
dotnet build mods/owlstorage/Server/Owlstorage.csproj -c Release -p:LocalExileRoot=<LocalExile checkout>
```

## English

Owlstorage lets you use a currency item from your personal stash on the nearest strongbox, essence monolith or Vaal
side area entrance when you do not carry that currency. These are the world objects whose modifiers currency can
change. The target handles the currency exactly as it normally does: the same currency effects, rolls, restrictions
and success-only charge apply.

On entering an area Owlstorage sends the client the personal stash tabs that hold stackable currency. That lets the
target's native quick-currency buttons offer a currency held in the stash even when your bags do not have it. A click
uses the normal handler: it checks carried inventories first and then pays from the stash. The
`/owlstorage <currency>` command remains available as a chat alternative.

Stand within the normal interaction range of a strongbox, essence monolith or Vaal side area entrance and enter
`/owlstorage <currency>` (for example, `/owlstorage Chaos Orb` or `/owlstorage Vaal Orb`). The full English item name
is matched first; an unambiguous part of a name also works.

- If the currency is in your main or expanded inventory, Owlstorage uses that stack first. Otherwise one unit is taken
  from your personal stash, checking the Currency tab first and then the other visible personal tabs. Trade and folder
  tabs are skipped. Public tabs are allowed when they hold the selected stack.
- If the stash has no matching currency, or the target refuses the currency under its usual rules, nothing is used.
- Only the nearest strongbox, essence monolith or Vaal side area entrance within the normal interaction range is
  tried. A Vaal side area entrance still needs its usual map condition (Lucid Dreams) and map ownership.
- The currency and the target's result are handled by LocalExile's existing world-object currency path. Owlstorage
  only adds the stash as its payment source.

Owlstorage is a server-only mod; no LECE client plugin is needed.

Owlstorage needs LocalExile's `WorldObjectCurrencySources` hook, which is not part of a release yet. The manifest
lists the latest release (`0.9.1-beta`) for now; a release that includes the hook is required before the mod works.
