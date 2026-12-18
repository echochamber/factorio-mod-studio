-- Interactive preview handlers executed inside Menu Designer's Lua 5.4 sandbox.
local shipments = 0

on("on_gui_click", function(event)
  local el = event.element
  if not el then return end

  if el.name == "accept_btn" then
    shipments = shipments + 1
    local bar = find("stock_bar")
    if bar then
      bar.value = math.max(0, bar.value - 0.18)
    end
    print("Accepted orbital shipment #" .. tostring(shipments))
  elseif el.name == "decline_btn" then
    local bar = find("stock_bar")
    if bar then
      bar.value = 1.0
    end
    print("Declined offer and restocked orbital depot")
  end
end)
