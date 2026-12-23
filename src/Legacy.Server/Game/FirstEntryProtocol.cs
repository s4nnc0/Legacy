using Legacy.Server.Battle;
using Legacy.Server.Persistence;
using Legacy.Server.World;

namespace Legacy.Server.Game;

public static class FirstEntryProtocol
{
    public static GameProtocolResult Apply(GameSessionContext session, ReadOnlySpan<byte> request,
        GameProtocolResult response, WorldSnapshot world, IGameRepository repository,
        BattleHandoffRegistry handoffs, BattlePresentation presentation)
        => ScenePresence.Apply(session, request, CityTownAmbience.Apply(session, request, CityPeachGarden.Apply(session, request, CityForceRecords.Apply(session, request, CityHouseReturn.Apply(session, request, TutorialCompletion.Apply(session, request, CityGuildRoom.Apply(session, request, CityArrivals.Apply(session, request,
            Legacy.Server.Game.Scenario.RetailGuildRoom.Apply(session, request, Legacy.Server.Game.Scenario.RetailDoors.Apply(session, request,
            CityTaverns.Apply(session, request, CityCourtyard.Apply(session, request,
            ClientDisplaySettings.Apply(session, request,
                CityNpcPopulation.Apply(session, request,
                    OutdoorIntroductionProtocol.Apply(session, request,
                        HouseIntroductionProtocol.Apply(session, request, response, world, repository),
                        world, repository, handoffs, presentation),
                    world)),
            world), world, repository), world, repository), world), world), world), world, repository), world, repository), repository), world), world, repository), world, repository);
}
