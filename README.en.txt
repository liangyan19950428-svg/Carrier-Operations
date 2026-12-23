Carrier Operations — 0.12.3 development preview
Terra Invicta 1.0.65

Design strike craft and operate them from carriers, orbital airbases and surface airbases. The mod follows the game's selected language: Simplified Chinese or English. Other languages use English. Aircraft can use dedicated AI control or manual orders.

Version 0.12.3 fixes a crash when AI or player fleets evaluate surface landing sites. It also fixes loading saved aircraft designs and baselines. The game checks resupply eligibility, and the airfield launch discount still applies. You can continue a 0.12.2 campaign.

GETTING STARTED
Research the aircraft and support projects, then select an aircraft hull in the ship designer. The four types are Carrier Strike Craft, Advanced Carrier Strike Craft, Neurally Integrated Carrier Strike Craft and Autonomous Carrier Strike Craft. Install a baseline loadout or configure the craft yourself, check acceleration, delta-v, power and cooling, then save its standard design.

Each type has one current standard design. Existing equipped aircraft retain their original design; saving a new standard does not refit them for free. Aircraft cannot be built as independent ships in the normal shipyard menu. A carrier's hangars include aircraft when the carrier is built; airbase aircraft are ordered in the Airbase Aircraft panel.

CARRIERS
Each hangar uses one ordinary utility slot and carries four matching aircraft. Hangars require a carrier or battlecarrier hull. Save a compatible aircraft standard before installing a hangar. Roman numerals on aviation facility icons identify their technology grade.

Aircraft and hangars add no mission control. Carrier hulls retain 3, 4 or 5 base mission control. Carrier prices and mass include all installed aircraft. Base construction times are 200, 240 and 270 days, matching the corresponding vanilla battleship, dreadnought and titan. Initial aircraft add no construction time. Normal shipyard, faction and campaign modifiers still apply.

Choose the aircraft assigned to the battle before combat. In tactical combat, use Launch Aircraft after their carrier has entered the battlefield. Each battle allows one attack wave; aircraft cannot land and launch a second wave. Auto-resolution also uses the aircraft selected before combat.

Hangars receive persistent callsigns from the game's air-animal name list, such as Eagle. Their four aircraft are Eagle-1 through Eagle-4. Callsigns are unique within a faction; later groups gain suffixes such as Eagle II. Partial launches, loading a save, changing the design name and replacing losses do not renumber the other aircraft.

SURVIVORS AND SUPPLIES
After battle, carriers use stored supplies to refuel and rearm survivors. Servicing one aircraft consumes one supply sortie. Supplies cannot repair damage. Light, fleet and expeditionary carriers have 24, 32 and 40 sorties; their battlecarrier counterparts have 10, 14 and 16. Capacity depends on the hull's theoretical maximum complement, so carrying fewer aircraft extends endurance. New aircraft begin fully supplied without spending the reserve.

Use Aircraft Servicing in the fleet orders to inspect reserves anywhere. At an operational shipyard owned by your faction, pay once to service every carrier in the fleet, replace losses and restock supplies. Working shipyards provide parallel capacity. Leaving pauses work; returning to the original yard resumes it. Ordinary ship repairs and aircraft servicing can proceed together.

AIRBASES
Each hab can have one aviation facility. Orbital facilities hold 8, 16 or 32 aircraft, with 1, 2 or 4 production positions. Surface facilities hold 16, 32 or 64 aircraft, with 2, 4 or 8 positions. The respective aircraft ceilings are Advanced, Neurally Integrated and Autonomous Strike Craft.

Open Airbase Aircraft from the hab screen, select a named blueprint and quantity, obtain a quotation and pay. Dropdown entries show the airframe, revision and compatible empty berths. Each completed aircraft becomes available independently. The panel shows the next and final delivery dates. Replacements may use a compatible current standard or the original design retained by an empty berth. Only purchased empty berths change design; existing aircraft need paid refits. Upgrades preserve aircraft and increase capacity.

Orbital airbases support their own orbit. Surface airbases cover their body's interface orbits. Use the body's aircraft operation to choose a target, launch facility and quantity. After confirmation, choose how to engage or cancel. The confirmation bar can be collapsed. Airbase aircraft enter as battle participants and reinforcements, without a carrier launch step.

After a sortie, seven operational days restore survivors and replenish fuel and ammunition. Only new aircraft and losses require construction payment; servicing is included in facility upkeep. Power loss, upgrading and combat pause production and recovery. Previous/Next Airbase navigates between your faction's aviation facilities and clears the previous quotation.

AIRCRAFT CONTROL
The Carrier Strike role uses dedicated flight logic when the aircraft's native AI control switch is enabled. The launch panel can also enable AI for selected aircraft. The AI approaches, fires at approximately 600 km, escapes laterally, then coasts with its nose armor toward the threat when conditions permit. Acceleration, fuel, weapons and enemy motion affect its decisions.

Actual manual movement, target and weapon orders take control of the selected aircraft. Merely inspecting or selecting an aircraft does not. Enable AI again to resume automatic control.

ORBITAL CLEANUP
Integrated Orbital Airbases and Orbital Aviation Hubs can immediately remove one local debris cloud for 40 or 30 water, with a shared faction/orbit cooldown of 21 or 14 days. Basic orbital facilities and surface airbases cannot perform cleanup.

An operational nanofactory at the same station recovers metals, occasionally noble metals. Broadcasting facilities at the same Earth-orbit station provide a small global publicity effect. The first faction to proactively clear debris in an Earth interface orbit earns Starlight Custodians: 500 influence, 500 research and one strength-10 global publicity effect. Passive vanilla events and natural decay do not trigger this award. Publicity strength is not percentage points of support.

TRANSFERS AND REFITS
Open Transfer and refit from Airbase Aircraft or fleet Aircraft Servicing. Source and destination dropdowns show names, locations and free capacity. Check the compatible selected count and paid reservations, select aircraft, review the plan, then confirm. Selected rows stay highlighted. Carriers must dock at an owned orbital airbase or hold in an interface orbit covered by an owned surface airbase. Landed carriers can only transfer at their current base. Both endpoints must be out of combat and transit. Surface/orbit flights require ready aircraft; a shared port can receive damaged aircraft.

Each confirmed transfer adds seven operational days to the receiver's remaining cooldown. This affects the whole receiving airbase, or only the receiving carrier hangars. Aircraft in reception cannot be transferred again. Transfers preserve aircraft identity and condition and do not replenish carrier supplies. Airbases restore aircraft through normal servicing; carriers still require shipyards to repair damage.

Refit / retire aircraft converts aircraft to the saved standard of the same airframe. Reactor and drive classes may change freely when the final design meets research, aircraft equipment, power and cooling rules. Review and pay the actual quotation. Only aircraft that enter a workstation become unavailable; waiting aircraft can still launch. Refits share production/service workstations and deliver aircraft individually. Leaving the original yard pauses work. Canceling refunds unstarted work only; started work continues.

To change airframe type, transfer or retire the old aircraft, choose a new standard for an empty airbase squadron, then pay to build replacements. Retirement recovers part of undamaged hardware costs, excluding consumable fuel and ammunition. Use the native ship refit menu for aviation ships of the same hull. Compatible aircraft survive the refit; additional hangars are empty until aircraft are built or transferred. If the target has insufficient compatible capacity, first transfer or retire excess aircraft. Refits preserve supply reserves and restocking liabilities.

HUMAN FACTION AI
Human AI factions can develop designs, purchase aviation ships and aircraft, replace losses, refit and maintain their forces within researched equipment and resource budgets. Purchases preserve maintenance reserves and never order aircraft as independent ships. Airports and power infrastructure use native paid construction. Airbase raids require a favorable strength assessment. This system does not spend the player's resources or modify alien factions.

DEVELOPMENT TESTING
Combat strength includes ready aircraft and avoids counting both stored aircraft and their deployed entities. Version 0.12.1 can continue CO_TEST_FRESH_0120_2045-07-08 or its later saves; no restart is required. Earlier development inventories are not migrated. Only the marked fixture receives test research, facilities, inventory and accelerated delivery through native APIs. Compilation and static checks do not replace in-game validation. See the bilingual 0.12.1 release notes for interface checks and optional performance logging.
