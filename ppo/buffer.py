import torch


class RolloutBuffer:
    """
    Stores one rollout of experience for several agents acting in parallel.
    Layout is [step, agent]: each agent is treated like its own parallel game.
    """

    def __init__(self, num_steps: int, num_agents: int, obs_dim: int, act_dim: int,
                 gamma: float = 0.99, gae_lambda: float = 0.95):
        self.num_steps = num_steps
        self.num_agents = num_agents
        self.gamma = gamma
        self.gae_lambda = gae_lambda

        # What happened during the rollout
        self.obs       = torch.zeros(num_steps, num_agents, obs_dim)
        self.actions   = torch.zeros(num_steps, num_agents, act_dim)
        self.log_probs = torch.zeros(num_steps, num_agents)
        self.rewards   = torch.zeros(num_steps, num_agents)
        self.dones     = torch.zeros(num_steps, num_agents)   # 1 = episode ended AFTER this step
        self.values    = torch.zeros(num_steps, num_agents)

        # Computed after the rollout
        self.advantages = torch.zeros(num_steps, num_agents)
        self.returns    = torch.zeros(num_steps, num_agents)

        self.step = 0

    def add(self, obs, action, log_prob, reward, done, value):
        """Store one env.step() worth of data for all agents."""
        if self.step >= self.num_steps:
            raise RuntimeError("Buffer is full: compute advantages, update, then reset().")

        t = self.step
        self.obs[t]       = torch.as_tensor(obs, dtype=torch.float32)
        self.actions[t]   = torch.as_tensor(action, dtype=torch.float32)
        self.log_probs[t] = torch.as_tensor(log_prob, dtype=torch.float32)
        self.rewards[t]   = torch.as_tensor(reward, dtype=torch.float32)
        self.dones[t]     = torch.as_tensor(done, dtype=torch.float32)
        self.values[t]    = torch.as_tensor(value, dtype=torch.float32)
        self.step += 1

    def is_full(self) -> bool:
        return self.step == self.num_steps

    def compute_advantages(self, last_value):
        """
        GAE, computed backwards in time.
        last_value = critic's V(s) for the observation AFTER the final stored step
                     (needed because the rollout usually stops mid-episode).
        """
        last_value = torch.as_tensor(last_value, dtype=torch.float32)
        last_gae = torch.zeros(self.num_agents)

        for t in reversed(range(self.num_steps)):
            next_value = last_value if t == self.num_steps - 1 else self.values[t + 1]
            next_non_terminal = 1.0 - self.dones[t]   # 0 cuts off the next episode

            delta = self.rewards[t] + self.gamma * next_value * next_non_terminal - self.values[t]
            last_gae = delta + self.gamma * self.gae_lambda * next_non_terminal * last_gae
            self.advantages[t] = last_gae

        # What the critic should have predicted = advantage + its own guess
        self.returns = self.advantages + self.values

    def get_minibatches(self, minibatch_size: int):
        """Flatten [step, agent] into one list, shuffle, and yield small batches."""
        total = self.num_steps * self.num_agents

        b_obs        = self.obs.reshape(total, -1)
        b_actions    = self.actions.reshape(total, -1)
        b_log_probs  = self.log_probs.reshape(total)
        b_advantages = self.advantages.reshape(total)
        b_returns    = self.returns.reshape(total)
        b_values     = self.values.reshape(total)

        indices = torch.randperm(total)
        for start in range(0, total, minibatch_size):
            idx = indices[start:start + minibatch_size]
            yield {
                "obs": b_obs[idx],
                "actions": b_actions[idx],
                "log_probs": b_log_probs[idx],
                "advantages": b_advantages[idx],
                "returns": b_returns[idx],
                "values": b_values[idx],
            }

    def reset(self):
        self.step = 0


if __name__ == "__main__":
    # Hand-checkable test: gamma=0.5, lambda=1, all values = 0
    # -> advantages are just discounted rewards, cut at episode ends.
    buf = RolloutBuffer(num_steps=3, num_agents=2, obs_dim=9, act_dim=3,
                        gamma=0.5, gae_lambda=1.0)

    # agent0: episode ends after the LAST step  -> dones [0, 0, 1]
    # agent1: episode ends after the FIRST step -> dones [1, 0, 0]
    dones = [[0, 1], [0, 0], [1, 0]]
    for t in range(3):
        buf.add(obs=torch.zeros(2, 9), action=torch.zeros(2, 3), log_prob=torch.zeros(2),
                reward=torch.ones(2), done=torch.tensor(dones[t]), value=torch.zeros(2))

    buf.compute_advantages(last_value=torch.tensor([10.0, 10.0]))
    print("agent0 advantages:", buf.advantages[:, 0].tolist(), " expected [1.75, 1.5, 1.0]")
    print("agent1 advantages:", buf.advantages[:, 1].tolist(), " expected [1.0, 4.0, 6.0]")

    sizes = [len(mb["obs"]) for mb in buf.get_minibatches(minibatch_size=4)]
    print("minibatch sizes:", sizes, " expected [4, 2]")