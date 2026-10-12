import time
import numpy as np
from mlagents_envs.environment import UnityEnvironment, ActionTuple
from mlagents_envs.side_channel.engine_configuration_channel import EngineConfigurationChannel


class UnityMultiAgentEnv:
    """
    Makes the PadelAI Unity scene look like N parallel gym-style environments.
    Every agent (from both teams) gets a fixed slot 0..N-1.
    """

    def __init__(self, file_name=None, time_scale=20.0, timeout_wait=120, seed=1):
        self.engine = EngineConfigurationChannel()
        print("Waiting for Unity... press Play in the Editor now.")
        self.env = UnityEnvironment(file_name=file_name, seed=seed,
                                    side_channels=[self.engine], timeout_wait=timeout_wait)
        self.engine.set_configuration_parameters(time_scale=time_scale)
        self.env.reset()

        # Both teams' behaviors, in a fixed order: ['Agent001?team=0', 'Agent001?team=1']
        self.behavior_names = sorted(self.env.behavior_specs.keys())
        spec = self.env.behavior_specs[self.behavior_names[0]]
        self.obs_dim = spec.observation_specs[0].shape[0]     # 9
        self.act_dim = spec.action_spec.continuous_size       # 3

        # Give every agent a fixed slot: slot -> (behavior_name, agent_id)
        self.slots = []
        for name in self.behavior_names:
            decision_steps, _ = self.env.get_steps(name)
            for agent_id in sorted(decision_steps.agent_id):
                self.slots.append((name, int(agent_id)))
        self.num_agents = len(self.slots)
        self.slot_of = {key: i for i, key in enumerate(self.slots)}
        self.team_of_slot = [int(name.split("team=")[-1]) for name, _ in self.slots]

        # Per-slot episode bookkeeping (for logging)
        self.ep_return = np.zeros(self.num_agents)
        self.ep_length = np.zeros(self.num_agents, dtype=int)
        self.finished_episodes = []      # list of (return, length, was_interrupted)

        self._obs = self._read_obs_after_reset()
        print(f"Connected: {self.num_agents} agents, obs_dim={self.obs_dim}, act_dim={self.act_dim}")
        print("Slots:", [(i, name, aid) for i, (name, aid) in enumerate(self.slots)])

    def _read_obs_after_reset(self):
        obs = np.zeros((self.num_agents, self.obs_dim), dtype=np.float32)
        for name in self.behavior_names:
            decision_steps, _ = self.env.get_steps(name)
            for agent_id in decision_steps.agent_id:
                obs[self.slot_of[(name, int(agent_id))]] = decision_steps[agent_id].obs[0]
        return obs

    def reset(self):
        """Current observations of all agents, shape (num_agents, obs_dim)."""
        return self._obs.copy()

    def step(self, actions):
        """
        actions: (num_agents, act_dim), already clipped to [-1, 1]
        returns: next_obs, rewards, terminated, truncated, final_obs
          - next_obs:  obs to act on next (the NEW episode's first obs if an agent just finished)
          - final_obs: last obs of the episode that just ended (only meaningful where done)
        """
        actions = np.asarray(actions, dtype=np.float32)
        n = self.num_agents

        # 1) Send each agent its action
        for i, (name, agent_id) in enumerate(self.slots):
            self.env.set_action_for_agent(name, agent_id, ActionTuple(continuous=actions[i:i + 1]))

        rewards = np.zeros(n, dtype=np.float32)
        terminated = np.zeros(n, dtype=bool)
        truncated = np.zeros(n, dtype=bool)
        final_obs = np.zeros((n, self.obs_dim), dtype=np.float32)
        next_obs = np.zeros((n, self.obs_dim), dtype=np.float32)
        got_decision = np.zeros(n, dtype=bool)

        # 2) Advance Unity until EVERY agent asks for its next action.
        #    Unity may stop early with "terminal-only" messages when an agent's episode ends
        #    between two decisions (e.g. it fell off on a physics step).
        for _ in range(100):  # safety limit against an endless loop
            self.env.step()

            for name in self.behavior_names:
                decision_steps, terminal_steps = self.env.get_steps(name)

                # 3) Agents whose episode just ended: final reward + final obs
                for agent_id in terminal_steps.agent_id:
                    i = self.slot_of[(name, int(agent_id))]
                    ts = terminal_steps[agent_id]
                    rewards[i] += ts.reward
                    final_obs[i] = ts.obs[0]
                    if ts.interrupted:
                        truncated[i] = True  # cut by MaxStep: future NOT zero -> bootstrap later
                    else:
                        terminated[i] = True  # real ending (fell off): future is zero

                # 4) Agents asking for the next action: their observation
                for agent_id in decision_steps.agent_id:
                    i = self.slot_of[(name, int(agent_id))]
                    if got_decision[i]:
                        raise RuntimeError(f"Agent {self.slots[i]} asked for two decisions in one step.")
                    ds = decision_steps[agent_id]
                    if not (terminated[i] or truncated[i]):
                        rewards[i] += ds.reward  # (a just-reset agent's reward belongs to its new episode)
                    next_obs[i] = ds.obs[0]
                    got_decision[i] = True

            if got_decision.all():
                break
        else:
            missing = [self.slots[i] for i in range(n) if not got_decision[i]]
            raise RuntimeError(f"Agents never requested a decision: {missing}")

        # 5) Episode bookkeeping for logging
        self.ep_return += rewards
        self.ep_length += 1
        for i in np.where(terminated | truncated)[0]:
            self.finished_episodes.append((self.ep_return[i], self.ep_length[i], bool(truncated[i])))
            self.ep_return[i] = 0.0
            self.ep_length[i] = 0

        self._obs = next_obs
        return next_obs.copy(), rewards, terminated, truncated, final_obs

    def pop_finished_episodes(self):
        eps, self.finished_episodes = self.finished_episodes, []
        return eps

    def close(self):
        self.env.close()


if __name__ == "__main__":
    # Test: random actions at 20x speed, check shapes and episode handling
    env = UnityMultiAgentEnv(time_scale=20.0)
    obs = env.reset()
    print("obs shape:", obs.shape, "| teams per slot:", env.team_of_slot)

    start = time.time()
    num_steps = 1000
    n_term = n_trunc = 0
    for t in range(num_steps):
        actions = np.random.uniform(-1, 1, size=(env.num_agents, env.act_dim))
        obs, rewards, terminated, truncated, final_obs = env.step(actions)
        n_term += terminated.sum()
        n_trunc += truncated.sum()
        if t == 0:
            print("first step -> rewards:", rewards, "| obs shape:", obs.shape)

    eps = env.pop_finished_episodes()
    elapsed = time.time() - start
    print(f"\n{num_steps} steps in {elapsed:.1f}s ({num_steps / elapsed:.0f} steps/s)")
    print(f"episodes finished: {len(eps)}  (terminated {n_term}, truncated {n_trunc})")
    if eps:
        print(f"avg return {np.mean([e[0] for e in eps]):.1f} | avg length {np.mean([e[1] for e in eps]):.0f} decisions")
    env.close()