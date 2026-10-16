import numpy as np
from mlagents_envs.environment import UnityEnvironment, ActionTuple
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel


def main():
    # Side channel lets Python control Unity's simulation speed
    engine = EngineConfigurationChannel()

    print("Waiting for Unity... press Play in the Editor now.")
    env = UnityEnvironment(file_name=None, side_channels=[engine])  # None = connect to the Editor
    engine.set_configuration_parameters(time_scale=1.0)              # 1 = real time, so you can watch
    env.reset()

    # 1) What behaviors exist and what do they look like?
    behavior_names = list(env.behavior_specs.keys())
    print("\nBehaviors:", behavior_names)

    for name in behavior_names:
        spec = env.behavior_specs[name]
        print(f"\n[{name}]")
        print("  observation shapes:", [obs.shape for obs in spec.observation_specs])
        print("  continuous actions:", spec.action_spec.continuous_size)
        print("  discrete branches :", spec.action_spec.discrete_branches)

    # 2) Run 500 simulation steps with random actions
    for step in range(500):
        for name in behavior_names:
            decision_steps, terminal_steps = env.get_steps(name)
            n_deciding = len(decision_steps)

            if n_deciding > 0:
                action_size = env.behavior_specs[name].action_spec.continuous_size
                random_actions = np.random.uniform(-1, 1, size=(n_deciding, action_size)).astype(np.float32)
                env.set_actions(name, ActionTuple(continuous=random_actions))

                if step < 20 or step % 50 == 0:
                    print(f"\nstep {step} [{name}]")
                    print("  agent ids  :", decision_steps.agent_id)
                    print("  rewards    :", np.round(decision_steps.reward, 3))
                    print("  obs[agent0]:", np.round(decision_steps.obs[0][0], 2))

            if len(terminal_steps) > 0:
                print(f"\nstep {step} [{name}] EPISODE ENDED for agents {terminal_steps.agent_id}, "
                      f"interrupted={terminal_steps.interrupted}")

        env.step()

    env.close()
    print("\nDone.")


if __name__ == "__main__":
    main()