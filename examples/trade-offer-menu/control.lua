local trade_offer = require("scripts.menus.trade-offer")

local function ensure_storage()
  storage.windows = storage.windows or {}
end

local function close_window(player)
  ensure_storage()
  local existing = player.gui.screen.market_window
  if existing and existing.valid then
    existing.destroy()
  end
  storage.windows[player.index] = nil
end

local function toggle_window(player)
  ensure_storage()
  if player.gui.screen.market_window then
    close_window(player)
    return
  end

  local built = trade_offer.build(player.gui.screen)
  built.root.auto_center = true
  player.opened = built.root
  storage.windows[player.index] = built.refs
end

script.on_init(ensure_storage)
script.on_configuration_changed(ensure_storage)

script.on_event(defines.events.on_lua_shortcut, function(event)
  if event.prototype_name ~= "trade-offer-shortcut" then return end
  local player = game.get_player(event.player_index)
  if player then toggle_window(player) end
end)

script.on_event("trade-offer-toggle", function(event)
  local player = game.get_player(event.player_index)
  if player then toggle_window(player) end
end)

script.on_event(defines.events.on_gui_closed, function(event)
  if event.element and event.element.valid and event.element.name == "market_window" then
    local player = game.get_player(event.player_index)
    if player then close_window(player) end
  end
end)

script.on_event(defines.events.on_gui_click, function(event)
  local el = event.element
  if not (el and el.valid) then return end
  local player = game.get_player(event.player_index)
  if not player then return end

  ensure_storage()
  local refs = storage.windows[player.index]
  if not refs then return end

  if el.name == "accept_btn" then
    local bar = refs.stock_bar
    if bar and bar.valid then
      bar.value = math.max(0, bar.value - 0.18)
    end
    player.print("Orbital Trade Offer accepted.")
  elseif el.name == "decline_btn" then
    close_window(player)
  end
end)
