import numpy as np
import torch
import torch.nn as nn
from torch.distributions import Normal


def layer_init(layer, std=np.sqrt(2), bias_const=0.0):
    """Orthogonal weight init + zero bias (standard for PPO)."""
    nn.init.orthogonal_(layer.weight, std)
    nn.init.constant_(layer.bias, bias_const)
    return layer


class ActorCritic(nn.Module):
    def __init__(self, obs_dim: int, act_dim: int, hidden: int = 128):
        super().__init__()

        # Critic: observation -> V(s), a single number "how good is this state"
        self.critic = nn.Sequential(
            layer_init(nn.Linear(obs_dim, hidden)), nn.Tanh(),
            layer_init(nn.Linear(hidden, hidden)), nn.Tanh(),
            layer_init(nn.Linear(hidden, 1), std=1.0),
        )

        # Actor: observation -> mean of each action dimension
        self.actor_mean = nn.Sequential(
            layer_init(nn.Linear(obs_dim, hidden)), nn.Tanh(),
            layer_init(nn.Linear(hidden, hidden)), nn.Tanh(),
            layer_init(nn.Linear(hidden, act_dim), std=0.01),
        )

        # Exploration noise: one learnable log-std per action dimension (state-independent)
        self.actor_logstd = nn.Parameter(torch.zeros(act_dim))

    def get_value(self, obs: torch.Tensor) -> torch.Tensor:
        return self.critic(obs).squeeze(-1)

    def get_action_and_value(self, obs: torch.Tensor, action: torch.Tensor = None):
        mean = self.actor_mean(obs)
        std = self.actor_logstd.exp().expand_as(mean)
        dist = Normal(mean, std)

        if action is None:          # acting in the environment: sample a new action
            action = dist.sample()

        log_prob = dist.log_prob(action).sum(-1)   # joint log-prob over the 3 action dims
        entropy = dist.entropy().sum(-1)
        value = self.critic(obs).squeeze(-1)
        return action, log_prob, entropy, value


if __name__ == "__main__":
    # Quick self-test with the shapes Unity gave us: 9 obs, 3 actions, 4 agents
    net = ActorCritic(obs_dim=9, act_dim=3)
    obs = torch.randn(4, 9)

    action, log_prob, entropy, value = net.get_action_and_value(obs)
    print("action  :", action.shape)
    print("log_prob:", log_prob.shape)
    print("entropy :", entropy.shape)
    print("value   :", value.shape)

    # Re-evaluating the same actions must give the same log-probs (used in the PPO update)
    _, log_prob2, _, _ = net.get_action_and_value(obs, action)
    print("log-prob consistent:", torch.allclose(log_prob, log_prob2))
    print("parameters:", sum(p.numel() for p in net.parameters()))